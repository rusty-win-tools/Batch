use anyhow::{Context, Result, bail, ensure};
use rusty_batch_engine::{
    clock::{self, Clock},
    history::{self, Report, Run},
    plan::{self, Format, Group, Row, Rule, Step},
    win,
};
use serde::Deserialize;
use serde_json::{Value, json};
use std::{
    fs::{self, File, OpenOptions},
    os::windows::fs::OpenOptionsExt,
    path::{Path, PathBuf},
    sync::{
        Arc, Mutex,
        atomic::{AtomicBool, Ordering},
    },
    thread::{self, JoinHandle},
};

#[derive(Deserialize)]
#[serde(tag = "kind", rename_all = "camelCase")]
enum InputRule {
    Affix {
        prefix: String,
        suffix: String,
    },
    Replace {
        find: String,
        with: String,
    },
    Number {
        start: u32,
        digits: usize,
        append: bool,
    },
    Case {
        upper: bool,
    },
    Organize {
        by: String,
        folder: String,
    },
    Resize {
        width: u32,
        height: u32,
        fit: bool,
    },
    Convert {
        format: String,
    },
    Offset {
        earlier: bool,
        days: u32,
        hours: u8,
        minutes: u8,
        seconds: u8,
    },
    Pair {
        recorded: String,
        actual: String,
    },
}

impl InputRule {
    fn step(self) -> Result<Step> {
        let rule = match self {
            Self::Affix { prefix, suffix } => {
                ensure!(
                    prefix.len() <= 1020 && suffix.len() <= 1020,
                    "Affix is too long."
                );
                Rule::Affix { prefix, suffix }
            }
            Self::Replace { find, with } => {
                ensure!(
                    !find.is_empty() && find.len() <= 1020 && with.len() <= 1020,
                    "Enter a short, nonempty search string."
                );
                Rule::Replace { find, with }
            }
            Self::Number {
                start,
                digits,
                append,
            } => {
                ensure!(
                    start <= 999_999 && (1..=9).contains(&digits),
                    "Check the numbering range."
                );
                Rule::Number {
                    start,
                    digits,
                    append,
                }
            }
            Self::Case { upper } => Rule::Case { upper },
            Self::Organize { by, folder } => Rule::Organize(match by.as_str() {
                "extension" => Group::Extension,
                "type" => Group::Kind,
                "month" => Group::Month,
                "folder" => Group::Folder(folder),
                _ => bail!("Choose a grouping method."),
            }),
            Self::Resize { width, height, fit } => {
                ensure!(
                    (1..=plan::MAX_EDGE).contains(&width) && (1..=plan::MAX_EDGE).contains(&height),
                    "Choose dimensions between 1 and 16,384 pixels."
                );
                Rule::Resize { width, height, fit }
            }
            Self::Convert { format } => Rule::Convert(match format.as_str() {
                "PNG" => Format::Png,
                "JPEG" => Format::Jpeg,
                "WebP" => Format::WebP,
                "BMP" => Format::Bmp,
                _ => bail!("Choose PNG, JPEG, WebP or BMP."),
            }),
            Self::Offset {
                earlier,
                days,
                hours,
                minutes,
                seconds,
            } => {
                ensure!(days <= 3_652_058, "Check the correction in days.");
                Rule::Clock(Clock {
                    earlier,
                    days,
                    hours,
                    minutes,
                    seconds,
                    ..Clock::default()
                })
            }
            Self::Pair { recorded, actual } => Rule::Clock(Clock {
                pair: true,
                recorded,
                actual,
                ..Clock::default()
            }),
        };
        Ok(rule.into())
    }
}

#[derive(Deserialize)]
#[serde(tag = "op", rename_all = "camelCase")]
enum Command {
    Add {
        files: Vec<PathBuf>,
        inputs: Vec<PathBuf>,
    },
    Capture {
        path: PathBuf,
    },
    Preview {
        files: Vec<PathBuf>,
        rules: Vec<InputRule>,
        #[serde(default)]
        live: bool,
    },
    Apply {
        id: u64,
    },
    History,
    ReviewUndo {
        revision: u64,
        index: usize,
    },
    Undo {
        id: u64,
        forget: bool,
    },
    Stop,
    Status,
}

struct Batch {
    id: u64,
    rows: Vec<Row>,
    steps: Vec<Step>,
}

struct Job {
    cancel: Arc<AtomicBool>,
    progress: Arc<Mutex<(usize, usize, PathBuf)>>,
    worker: JoinHandle<Result<Report>>,
    items: Vec<(PathBuf, PathBuf)>,
}

#[derive(Default)]
pub struct Engine {
    root: Option<PathBuf>,
    revision: u64,
    pending: Option<Batch>,
    history: Vec<Run>,
    history_id: u64,
    reverse: Option<(u64, usize)>,
    job: Option<Job>,
}

impl Drop for Engine {
    fn drop(&mut self) {
        if let Some(job) = self.job.take() {
            job.cancel.store(true, Ordering::Relaxed);
            let _ = job.worker.join();
        }
    }
}

fn describe(row: &Row) -> Value {
    let action = if row.issue.is_some() {
        "Blocked"
    } else if row.skipped.is_some() {
        "Skipped"
    } else if !row.changed() {
        "Unchanged"
    } else if row.is_copy() {
        "Copy"
    } else if row.target.parent() != row.source.parent() {
        "Move"
    } else {
        "Rename"
    };
    let mut details = vec![];
    if let Some(reason) = row.issue.as_ref().or(row.skipped.as_ref()) {
        details.push(reason.clone());
    }
    if let Some(image) = &row.image {
        let (w, h) = image.before;
        let (x, y) = image.after();
        details.push(format!(
            "{w} × {h} → {x} × {y} · {}",
            image.format.extension().to_uppercase()
        ));
    }
    if let Some(edit) = &row.clock {
        details.push(edit.details());
    }
    json!({"action":action, "source":row.source,"target":row.target,
        "before":row.name(),"after":row.relative(),"details":details.join("\n"),
        "size":row.stamp.map(|stamp| stamp.size),
        "capture":row.clock.as_ref().map(|edit| &edit.capture().before),
        "corrected":row.clock.as_ref().map(|edit| &edit.capture().after)})
}

fn check_inputs(files: &[PathBuf]) -> Result<()> {
    ensure!(files.len() <= 5000, "Choose up to 5,000 files.");
    let mut checked = std::collections::HashSet::new();
    for file in files {
        win::check_path(file).with_context(|| format!("Check {}", file.display()))?;
        let drive = file.as_os_str().as_encoded_bytes()[0].to_ascii_uppercase();
        if checked.insert(drive) {
            let root = [u16::from(drive), 58, 92, 0];
            let kind =
                unsafe { windows_sys::Win32::Storage::FileSystem::GetDriveTypeW(root.as_ptr()) };
            ensure!(
                matches!(kind, 2 | 3 | 5 | 6),
                "Choose a local drive: {}",
                file.display()
            );
        }
    }
    Ok(())
}

fn source(path: &Path) -> Result<File> {
    let _guard = win::directories(path.parent().context("Select a named file.")?, false)?;
    win::open(path, false)
}

fn add_inputs(files: Vec<PathBuf>, inputs: Vec<PathBuf>) -> Result<Vec<PathBuf>> {
    check_inputs(&files)?;
    check_inputs(&inputs)?;
    for path in &inputs {
        let _guard = win::directories(
            path.parent()
                .context("Select a named folder, not an entire drive.")?,
            false,
        )?;
        let metadata =
            fs::symlink_metadata(path).with_context(|| format!("Check {}", path.display()))?;
        win::regular(&metadata).with_context(|| format!("Check {}", path.display()))?;
        ensure!(
            metadata.is_dir() || metadata.is_file(),
            "Choose a regular file or folder: {}",
            path.display()
        );
    }
    let added = files.len();
    let next = plan::add_paths(files, inputs)?;
    check_inputs(&next[added..])?;
    for path in &next[added..] {
        source(path).with_context(|| format!("Check {}", path.display()))?;
    }
    Ok(next)
}

fn writer(root: &Path) -> Result<File> {
    let _guards = win::directories(root, true)?;
    let file = OpenOptions::new()
        .write(true)
        .create(true)
        .truncate(false)
        .share_mode(0)
        .custom_flags(windows_sys::Win32::Storage::FileSystem::FILE_FLAG_OPEN_REPARSE_POINT)
        .open(root.join("batch.lock"))
        .context(
            "Cannot reserve undo history. Close any other Batch preview that's applying changes.",
        )?;
    win::regular(&file.metadata()?)?;
    Ok(file)
}

fn undo_availability(action: &history::Action) -> Result<()> {
    let _output = source(&action.target)?;
    if action.is_copy() {
        source(&action.source).context("Original unavailable. The copy will be kept.")?;
    } else if action.source.to_string_lossy().to_uppercase()
        != action.target.to_string_lossy().to_uppercase()
    {
        let _guard = win::directories(
            action
                .source
                .parent()
                .context("Invalid original location")?,
            false,
        )?;
        ensure!(
            !action.source.try_exists()?,
            "Original location is occupied."
        );
    }
    Ok(())
}

fn outcomes(report: &Report, items: &[(PathBuf, PathBuf)]) -> Vec<Value> {
    let attempted = report.done + report.errors.len();
    // Classic history emits errors in processing order, prefixed by the complete source path.
    let mut errors = report.errors.iter().peekable();
    items
        .iter()
        .enumerate()
        .map(|(index, (source, target))| {
            let detail = errors
                .peek()
                .and_then(|message| message.strip_prefix(&format!("{}: ", source.display())));
            let state = if index >= attempted {
                "Not started"
            } else if detail.is_some() {
                errors.next();
                "Failed"
            } else {
                "Completed"
            };
            json!({"source":source, "target":target, "state":state, "error":detail})
        })
        .collect()
}

impl Engine {
    fn history_dir(&self) -> Result<PathBuf> {
        match &self.root {
            Some(root) => Ok(root.clone()),
            None => Ok(crate::data_dir()?.join("history")),
        }
    }

    pub fn handle(&mut self, request: &Value) -> Result<Value> {
        let command = serde_json::from_value(request.clone())?;
        match command {
            Command::Status => return self.status(),
            Command::Stop => {
                if let Some(job) = &self.job {
                    job.cancel.store(true, Ordering::Relaxed);
                }
                return Ok(json!(true));
            }
            _ => ensure!(self.job.is_none(), "Wait for the batch to finish."),
        }
        self.revision += 1;
        match command {
            Command::Add { files, inputs } => {
                let old = files.len();
                let next = add_inputs(files, inputs)?;
                if old != next.len() {
                    self.pending = None;
                }
                Ok(json!(next))
            }
            Command::Capture { path } => {
                check_inputs(std::slice::from_ref(&path))?;
                let edit = clock::Edit::read(&source(&path)?, 0)?;
                Ok(json!({"capture":edit.capture().before}))
            }
            Command::Preview { files, rules, live } => {
                self.pending = None;
                check_inputs(&files)?;
                ensure!(!files.is_empty(), "Add files first.");
                ensure!(
                    (1..=plan::MAX_RULES).contains(&rules.len()),
                    "Enable between 1 and 32 rules."
                );
                let steps = rules
                    .into_iter()
                    .map(InputRule::step)
                    .collect::<Result<Vec<_>>>()?;
                let rows = plan::preview(&files, &steps);
                let mut moves = 0;
                let mut copies = 0;
                let mut skipped = 0;
                let mut unchanged = 0;
                let mut blocked = 0;
                let mut correction = None;
                for row in &rows {
                    if row.issue.is_some() {
                        blocked += 1;
                    } else if row.skipped.is_some() {
                        skipped += 1;
                    } else if !row.changed() {
                        unchanged += 1;
                    } else if row.is_copy() {
                        copies += 1;
                        if let Some(edit) = &row.clock {
                            correction = Some(clock::describe(edit.offset));
                        }
                    } else {
                        moves += 1;
                    }
                }
                let id = if live { 0 } else { self.revision };
                let result = json!({"id":id,"rows":rows.iter().map(describe).collect::<Vec<_>>(),
                    "moves":moves,"copies":copies,"skipped":skipped,"unchanged":unchanged,
                    "blocked":blocked,"correction":correction});
                if !live && blocked == 0 && moves + copies > 0 {
                    self.pending = Some(Batch { id, rows, steps });
                }
                Ok(result)
            }
            Command::Apply { id } => {
                let batch = self
                    .pending
                    .take()
                    .filter(|p| p.id == id)
                    .context("Refresh the preview and resolve all blocked rows first.")?;
                let root = self.history_dir()?;
                let items = batch
                    .rows
                    .iter()
                    .filter(|row| row.changed())
                    .map(|row| (row.source.clone(), row.target.clone()))
                    .collect();
                self.start(items, move |progress| {
                    let _writer = writer(&root)?;
                    history::apply(&root, &batch.rows, &batch.steps, progress)
                })
            }
            Command::History => {
                self.reverse = None;
                self.history = history::list(&self.history_dir()?)?;
                self.history_id = self.revision;
                let runs: Vec<_> = self
                    .history
                    .iter()
                    .map(|run| {
                        json!({
                            "label":run.label,"count":run.records.len()
                        })
                    })
                    .collect();
                Ok(json!({"revision":self.history_id,"runs":runs}))
            }
            Command::ReviewUndo { revision, index } => {
                self.reverse = None;
                ensure!(revision == self.history_id, "Refresh history first.");
                let run = self.history.get(index).context("Select a run.")?;
                let records: Vec<_> = run.records.iter().rev().map(|(_, action)|
                    json!({"source":action.source,"target":action.target,"copy":action.is_copy(),
                        "issue":undo_availability(action).err().map(|error|format!("{error:#}"))})
                ).collect();
                self.reverse = Some((self.revision, index));
                Ok(json!({"id":self.revision,"label":run.label,"records":records}))
            }
            Command::Undo { id, forget } => {
                let (_, index) = self
                    .reverse
                    .take()
                    .filter(|(review, _)| *review == id)
                    .context("Review the undo records first.")?;
                let run = self.history.get(index).context("Refresh history.")?.clone();
                let root = self.history_dir()?;
                let items = run
                    .records
                    .iter()
                    .rev()
                    .map(|(_, action)| (action.target.clone(), action.source.clone()))
                    .collect();
                self.start(items, move |progress| {
                    let _writer = writer(&root)?;
                    history::undo(&run, forget, progress)
                })
            }
            Command::Stop | Command::Status => unreachable!(),
        }
    }

    fn start(
        &mut self,
        items: Vec<(PathBuf, PathBuf)>,
        run: impl FnOnce(&mut dyn FnMut(usize, usize, &Path) -> bool) -> Result<Report> + Send + 'static,
    ) -> Result<Value> {
        self.pending = None;
        self.reverse = None;
        self.history.clear();
        let cancel = Arc::new(AtomicBool::new(false));
        let stop = cancel.clone();
        let progress = Arc::new(Mutex::new((0, 0, PathBuf::new())));
        let updates = progress.clone();
        let worker = thread::Builder::new().spawn(move || {
            run(&mut |index, count, path| {
                if let Ok(mut state) = updates.lock() {
                    *state = (index, count, path.to_owned());
                }
                !stop.load(Ordering::Relaxed)
            })
        })?;
        self.job = Some(Job {
            cancel,
            progress,
            worker,
            items,
        });
        Ok(json!(true))
    }

    fn status(&mut self) -> Result<Value> {
        let job = self.job.as_ref().context("Nothing is running.")?;
        if job.worker.is_finished() {
            return self.finish();
        }
        let state = job
            .progress
            .lock()
            .map_err(|_| anyhow::anyhow!("Progress unavailable."))?;
        Ok(json!({"running":true,"index":state.0,"count":state.1,"path":state.2}))
    }

    fn finish(&mut self) -> Result<Value> {
        let job = self.job.take().context("Nothing is running.")?;
        let report = job
            .worker
            .join()
            .map_err(|_| anyhow::anyhow!("Batch stopped. Check undo history."))??;
        Ok(
            json!({"running":false,"done":report.done,"errors":report.errors,"stopped":report.stopped,
                "items":outcomes(&report, &job.items)}),
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::fs;

    #[test]
    fn editing_a_live_rule_replaces_the_projection_not_the_files() -> Result<()> {
        let fixture = tempfile::tempdir_in(std::env::current_dir()?)?;
        let input = fixture.path().join("entry.txt");
        fs::write(&input, "before")?;
        let mut engine = Engine::default();
        engine.root.replace(fixture.path().join("history"));
        let mut request = json!({"op":"preview","files":[input],"rules":[
            {"kind":"affix","prefix":"new-","suffix":""}
        ]});
        let reviewed = engine.handle(&request)?;
        request["live"] = json!(true);
        request["rules"][0]["prefix"] = json!("review-");
        let live = engine.handle(&request)?;
        assert_eq!(live["rows"][0]["after"], "review-entry.txt");
        for id in [&reviewed["id"], &live["id"]] {
            assert!(engine.handle(&json!({"op":"apply","id":id})).is_err());
        }
        request["rules"][0]["prefix"] = json!("");
        let unchanged = engine.handle(&request)?;
        assert_eq!(unchanged["unchanged"], 1);
        assert_eq!(unchanged["skipped"], 0);
        assert_eq!(fs::read_to_string(input)?, "before");
        assert_eq!(fs::read_dir(fixture.path())?.count(), 1);
        Ok(())
    }

    #[test]
    fn checked_batch_and_undo_both_require_their_own_review() -> Result<()> {
        let fixture = tempfile::tempdir_in(std::env::current_dir()?)?;
        let root = fixture.path();
        let input = root.join("one.txt");
        let output = root.join(r"Documents\one-07.txt");
        fs::write(&input, "sample")?;
        let mut engine = Engine::default();
        engine.root.replace(root.join("records"));
        let files = engine.handle(&json!({"op":"add","files":[],"inputs":[root,input]}))?;
        assert_eq!(files.as_array().unwrap().len(), 1);
        let plan = engine.handle(&json!({"op":"preview","files":files,"rules":[
            {"kind":"number","start":7,"digits":2,"append":true},
            {"kind":"organize","by":"type","folder":""}
        ]}))?;
        assert_eq!(plan["rows"][0]["target"], json!(output));
        assert!(!output.exists());
        engine.handle(&json!({"op":"apply","id":plan["id"]}))?;
        assert_eq!(engine.finish()?["done"], 1);
        assert!(!input.exists());
        assert!(
            engine
                .handle(&json!({"op":"undo","id":plan["id"],"forget":false}))
                .is_err()
        );
        let history = engine.handle(&json!({"op":"history"}))?;
        let run =
            engine.handle(&json!({"op":"reviewUndo","revision":history["revision"],"index":0}))?;
        assert_eq!(run["records"][0]["target"], json!(output));
        engine.handle(&json!({"op":"undo","id":run["id"],"forget":false}))?;
        assert_eq!(engine.finish()?["done"], 1);
        assert_eq!(fs::read_to_string(input)?, "sample");
        Ok(())
    }

    #[test]
    fn rejected_selection_preserves_review_and_incomplete_undo_retains_failed_record() -> Result<()>
    {
        let fixture = tempfile::tempdir_in(std::env::current_dir()?)?;
        let parent = fixture.path();
        let first = parent.join("one.txt");
        let second = parent.join("two.txt");
        fs::write(&first, "first")?;
        fs::write(&second, "second")?;
        let mut engine = Engine::default();
        engine.root.replace(parent.join("history"));
        let files = json!([first, second]);
        let plan = engine.handle(&json!({"op":"preview","files":files,
            "rules":[{"kind":"affix","prefix":"new-","suffix":""}]}))?;
        assert!(
            engine
                .handle(
                    &json!({"op":"add","files":files,"inputs":[parent, parent.join("missing")]})
                )
                .is_err()
        );
        engine.handle(&json!({"op":"apply","id":plan["id"]}))?;
        let completed = engine.finish()?;
        assert_eq!(completed["items"][1]["state"], "Completed");
        fs::write(&second, "keep")?;

        let history = engine.handle(&json!({"op":"history"}))?;
        let undo =
            engine.handle(&json!({"op":"reviewUndo","revision":history["revision"],"index":0}))?;
        assert_eq!(undo["records"][0]["source"], json!(second));
        assert!(undo["records"][0]["issue"].is_string());
        engine.handle(&json!({"op":"undo","id":undo["id"],"forget":false}))?;
        let report = engine.finish()?;
        assert_eq!(report["done"], 1);
        assert_eq!(report["items"][0]["state"], "Failed");
        assert!(report["items"][0]["error"].is_string());
        assert_eq!(report["items"][1]["state"], "Completed");
        assert_eq!(fs::read_to_string(&first)?, "first");
        assert_eq!(fs::read_to_string(&second)?, "keep");
        assert_eq!(
            engine.handle(&json!({"op":"history"}))?["runs"][0]["count"],
            1
        );
        Ok(())
    }

    #[test]
    fn writer_lock_and_stopped_rows_are_not_reported_as_completed() -> Result<()> {
        let fixture = tempfile::tempdir_in(std::env::current_dir()?)?;
        let root = fixture.path();
        let _held = writer(root)?;
        assert!(writer(root).is_err());
        let items = ["a", "b", "c"].map(|name| (root.join(name), root.join(format!("out-{name}"))));
        let report = Report {
            done: 1,
            errors: vec![format!("{}: Locked", items[1].0.display())],
            stopped: true,
        };
        let state = outcomes(&report, &items);
        assert_eq!(state[0]["state"], "Completed");
        assert_eq!(state[1]["error"], "Locked");
        assert_eq!(state[2]["state"], "Not started");
        Ok(())
    }

    #[test]
    fn stale_and_blocked_previews_never_modify_files() -> Result<()> {
        let fixture = tempfile::tempdir_in(std::env::current_dir()?)?;
        let root = fixture.path();
        let input = root.join("one.txt");
        fs::write(&input, "before")?;
        let mut engine = Engine::default();
        engine.root.replace(root.join("records"));
        let req = json!({"op":"preview","files":[input],"rules":[
            {"kind":"affix","prefix":"new-","suffix":""}
        ]});
        let first = engine.handle(&req)?;
        fs::write(&input, "changed")?;
        engine.handle(&json!({"op":"apply","id":first["id"]}))?;
        assert!(engine.finish().is_err());
        let target = root.join("new-one.txt");
        fs::write(&target, "keep")?;
        let second = engine.handle(&req)?;
        assert_eq!(second["blocked"], 1);
        assert!(
            engine
                .handle(&json!({"op":"apply","id":second["id"]}))
                .is_err()
        );
        assert_eq!(fs::read_to_string(input)?, "changed");
        assert_eq!(fs::read_to_string(target)?, "keep");
        Ok(())
    }
}

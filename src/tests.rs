use super::{
    history,
    plan::{self, Format, Group, Rule, Step},
    win,
};
use anyhow::Result;
use std::{fs, path::Path};
use tempfile::TempDir;

fn workspace() -> Result<TempDir> {
    Ok(TempDir::new_in(std::env::current_dir()?)?)
}

fn go(_: usize, _: usize, _: &Path) -> bool {
    true
}

#[test]
fn ordered_rename_move_and_persistent_undo() -> Result<()> {
    let dir = workspace()?;
    let root = dir.path();
    let log = root.join("history");
    fs::write(root.join("z.txt"), "second")?;
    fs::write(root.join("a.txt"), "first")?;
    let files = plan::add_paths(vec![], vec![root.into(), root.join("a.txt")])?;
    let steps: Vec<Step> = vec![
        Rule::Affix {
            prefix: "raw-".into(),
            suffix: "".into(),
        }
        .into(),
        Rule::Replace {
            find: "raw".into(),
            with: "post".into(),
        }
        .into(),
        Rule::Number {
            start: 7,
            digits: 2,
            append: true,
        }
        .into(),
        Rule::Organize(Group::Kind).into(),
    ];
    let rows = plan::preview(&files, &steps);
    assert_eq!(rows[0].relative(), r"Documents\post-a-07.txt", "{rows:#?}");
    assert_eq!(history::apply(&log, &rows, &steps, go)?.done, 2);
    drop(rows);
    assert_eq!(
        fs::read_to_string(root.join(r"Documents\post-z-08.txt"))?,
        "second"
    );
    assert!(!root.join("a.txt").exists());
    let runs = history::list(&log)?;
    assert_eq!(history::undo(&runs[0], false, go)?.done, 2);
    assert_eq!(fs::read_to_string(root.join("a.txt"))?, "first");
    assert!(history::list(&log)?.is_empty());
    Ok(())
}

#[test]
fn resize_and_convert_write_an_independent_copy() -> Result<()> {
    let dir = workspace()?;
    let src = dir.path().join("photo.png");
    let log = dir.path().join("history");
    image::RgbImage::from_pixel(120, 60, image::Rgb([30, 140, 200])).save(&src)?;
    let original = fs::read(&src)?;
    let steps = [
        Rule::Resize {
            width: 40,
            height: 40,
            fit: true,
        }
        .into(),
        Rule::Convert(Format::Jpeg).into(),
        Rule::Organize(Group::Extension).into(),
    ];
    let rows = plan::preview(std::slice::from_ref(&src), &steps);
    assert_eq!(rows[0].relative(), r"jpg\photo.jpg");
    let report = history::apply(&log, &rows, &steps, go)?;
    assert_eq!(report.done, 1, "{report:?}");
    let result = &rows[0].target;
    assert_eq!(
        image::guess_format(&fs::read(result)?)?,
        image::ImageFormat::Jpeg
    );
    assert_eq!(image::image_dimensions(result)?, (40, 20));
    assert_eq!(fs::read(&src)?, original);
    let report = history::undo(&history::list(&log)?[0], false, go)?;
    assert_eq!(report.done, 1, "{report:?}");
    assert!(!result.exists());
    assert_eq!(fs::read(src)?, original);
    Ok(())
}

#[test]
fn resize_only_respects_conflicts_and_undo_checks_bytes_not_just_metadata() -> Result<()> {
    let dir = workspace()?;
    let src = dir.path().join("source.png");
    let log = dir.path().join("history");
    image::RgbImage::new(32, 16).save(&src)?;
    let files = [src.clone()];
    let steps = [Rule::Resize {
        width: 16,
        height: 16,
        fit: false,
    }
    .into()];
    let rows = plan::preview(&files, &steps);
    let output = &rows[0].target;
    assert_ne!(output, &src);
    assert_eq!(history::apply(&log, &rows, &steps, go)?.done, 1);
    assert_eq!(image::image_dimensions(output)?, (16, 16));
    assert!(plan::preview(&files, &steps)[0].issue.is_some());
    let time = fs::metadata(&src)?.modified()?;
    let mut bytes = fs::read(&src)?;
    bytes[0] ^= 1;
    fs::write(&src, bytes)?;
    fs::File::options()
        .write(true)
        .open(&src)?
        .set_modified(time)?;
    let run = history::list(&log)?.remove(0);
    let report = history::undo(&run, false, go)?;
    assert_eq!(report.done, 0);
    assert!(output.exists());
    Ok(())
}

#[test]
fn preview_blocks_cycles_invalid_names_and_duplicate_targets() -> Result<()> {
    let dir = workspace()?;
    let files = [dir.path().join("2.txt"), dir.path().join("1.txt")];
    for file in &files {
        fs::write(file, "untouched")?;
    }
    let steps = [Rule::Number {
        start: 1,
        digits: 1,
        append: false,
    }
    .into()];
    let rows = plan::preview(&files, &steps);
    assert!(
        rows.iter()
            .all(|r| r.issue.as_ref().is_some_and(|i| i.contains("cycles")))
    );
    assert!(history::apply(&dir.path().join("history"), &rows, &steps, go).is_err());
    let steps = [Rule::Replace {
        find: "2".into(),
        with: "1".into(),
    }
    .into()];
    assert!(
        plan::preview(&files, &steps)
            .iter()
            .all(|r| r.issue.is_some())
    );
    for name in [
        "",
        "..",
        "CON.txt",
        "cOm1",
        "NUL .txt",
        "LPT².txt",
        "a?",
        "a:",
        "x.",
        "x ",
        r"..\a",
        "/b",
    ] {
        assert!(win::check_name(name).is_err(), "{name}");
    }
    let steps = [Rule::Organize(Group::Folder(r"..\other".into())).into()];
    assert!(
        plan::preview(&files, &steps)
            .iter()
            .all(|r| r.issue.is_some())
    );
    Ok(())
}

#[test]
fn changed_or_occupied_files_survive_even_after_preview_and_restart() -> Result<()> {
    let dir = workspace()?;
    let log = dir.path().join("history");
    let src = dir.path().join("a.txt");
    let dst = dir.path().join("b.txt");
    fs::write(&src, "original")?;
    let steps = [Rule::Replace {
        find: "a".into(),
        with: "b".into(),
    }
    .into()];
    let rows = plan::preview(std::slice::from_ref(&src), &steps);
    let report = history::apply(&log, &rows, &steps, |_, _, _| {
        fs::write(&dst, "late arrival").unwrap();
        true
    })?;
    assert_eq!(report.done, 0);
    assert_eq!(fs::read_to_string(&dst)?, "late arrival");
    assert_eq!(fs::read_to_string(&src)?, "original");
    fs::remove_file(&dst)?;
    assert_eq!(history::apply(&log, &rows, &steps, go)?.done, 1);
    fs::write(&src, "another file")?;
    let run = history::list(&log)?.remove(0);
    assert_eq!(history::undo(&run, false, go)?.done, 0);
    assert_eq!(fs::read_to_string(&src)?, "another file");
    fs::remove_file(&src)?;
    fs::write(&dst, "edited contents")?;
    assert_eq!(history::undo(&run, false, go)?.done, 0);
    assert_eq!(fs::read_to_string(&dst)?, "edited contents");
    assert_eq!(history::undo(&run, true, go)?.done, 1);
    assert!(dst.exists());
    Ok(())
}

#[test]
fn case_only_renames_are_reversible_and_cancel_is_per_file() -> Result<()> {
    let dir = workspace()?;
    let log = dir.path().join("history");
    let paths = [dir.path().join("first.txt"), dir.path().join("second.txt")];
    for file in &paths {
        fs::write(file, "text")?;
    }
    let steps = [Rule::Case { upper: true }.into()];
    let rows = plan::preview(&paths, &steps);
    let report = history::apply(&log, &rows, &steps, |n, _, _| n == 0)?;
    assert!(report.stopped);
    assert_eq!(report.done, 1, "{report:?}");
    let names = || {
        fs::read_dir(dir.path())
            .unwrap()
            .map(|e| e.unwrap().file_name())
            .collect::<Vec<_>>()
    };
    assert!(names().iter().any(|n| n == "FIRST.txt"));
    assert!(names().iter().any(|n| n == "second.txt"));
    assert_eq!(history::undo(&history::list(&log)?[0], false, go)?.done, 1);
    assert!(names().iter().any(|n| n == "first.txt"));
    Ok(())
}

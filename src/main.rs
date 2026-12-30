#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod app;
mod clock;
mod exif;
mod history;
mod plan;
mod win;

#[cfg(test)]
mod tests;

fn main() {
    pulse_ui::run("Batch", |cc, shell| {
        let paths = std::env::args_os().skip(1).map(Into::into).collect();
        app::Batch::new(&cc.egui_ctx, shell, paths)
    });
}

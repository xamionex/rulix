#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod app;
mod catalog;
mod config;
mod keys;
mod link;
mod mods;
mod rules;
mod share;
mod steam;
mod update;

fn main() -> eframe::Result<()> {
    if let Some(folder) = config::folder() {
        sas_ui::install_crash_log(folder, format!("Rulix {}", mods::VERSION));
    }
    let options = eframe::NativeOptions {
        viewport: egui::ViewportBuilder::default()
            .with_title(format!("Rulix (v{})", mods::VERSION))
            .with_inner_size([1400.0, 860.0])
            .with_min_inner_size([800.0, 500.0]),
        renderer: if std::env::var("SAS_GL").is_ok() {
            eframe::Renderer::Glow
        } else {
            eframe::Renderer::Wgpu
        },
        ..Default::default()
    };
    let result = eframe::run_native("Rulix", options, Box::new(|cc| Ok(Box::new(app::RulixApp::new(cc)))));
    sas_ui::restart_if_asked();
    result
}

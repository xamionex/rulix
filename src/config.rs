//! Settings of the app itself. The rules live in the game folder, see `rules.rs`.

use sas_parser::Game;
use sas_ui::Theme;
use serde::{Deserialize, Serialize};
use std::path::{Path, PathBuf};

#[derive(Clone, Debug, Default, Serialize, Deserialize)]
#[serde(default)]
pub struct Config {
    pub sas1_folder: Option<PathBuf>,
    pub sas2_folder: Option<PathBuf>,
    /// The game that was open last.
    pub sas1_open: bool,
    pub theme: Option<Theme>,
    /// Whether to ask GitHub for a newer Rulix at every start. Nothing until the user has answered.
    pub check_updates: Option<bool>,
    /// Whether to install a newer version without asking again. None until the user has answered.
    pub install_updates: Option<bool>,
    /// The version whose changelog the user has seen. "0" for users who come from a version without a changelog.
    pub last_version: Option<String>,
}

pub fn folder() -> Option<PathBuf> {
    if let Some(folder) = std::env::var_os("RULIX_CONFIG_DIR") {
        return Some(folder.into());
    }
    dirs::config_dir().map(|dir| dir.join("rulix"))
}

impl Config {
    pub fn load() -> Self {
        let text = folder().and_then(|dir| std::fs::read_to_string(dir.join("config.json")).ok());
        let mut config: Self = text.as_deref().and_then(|text| serde_json::from_str(text).ok()).unwrap_or_default();
        if config.last_version.is_none() {
            config.last_version = Some(if text.is_some() { "0" } else { env!("CARGO_PKG_VERSION") }.to_string());
        }
        config
    }

    pub fn save(&self) -> Result<(), String> {
        let dir = folder().ok_or("There is no folder for settings")?;
        let text = serde_json::to_string_pretty(self).map_err(|e| e.to_string())?;
        write_file(&dir.join("config.json"), &text)
    }

    pub fn game_folder(&self, game: Game) -> Option<&PathBuf> {
        match game {
            Game::Sas1 => self.sas1_folder.as_ref(),
            Game::Sas2 => self.sas2_folder.as_ref(),
        }
    }

    pub fn set_game_folder(&mut self, game: Game, folder: PathBuf) {
        match game {
            Game::Sas1 => self.sas1_folder = Some(folder),
            Game::Sas2 => self.sas2_folder = Some(folder),
        }
    }
}

/// Write through a second file, so a crash never leaves half a file behind.
pub fn write_file(path: &Path, text: &str) -> Result<(), String> {
    let write = || {
        if let Some(parent) = path.parent() {
            std::fs::create_dir_all(parent)?;
        }
        let part = path.with_extension("part");
        std::fs::write(&part, text)?;
        std::fs::rename(&part, path)
    };
    write().map_err(|e| format!("Could not write {}: {e}", path.display()))
}

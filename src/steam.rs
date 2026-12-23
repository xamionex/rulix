//! Finds installed games through Steam's own library files.

use sas_parser::{Game, detect_game_folder};
use std::path::{Path, PathBuf};

/// App id and usual folder name of each game.
const GAMES: [(Game, u32, &str); 2] = [
    (Game::Sas1, 283640, "Salt and Sanctuary"),
    (Game::Sas2, 1437400, "Project Mage"),
];

/// Key and value of a `"key" "value"` line in Steam's text files.
fn pair(line: &str) -> Option<(&str, String)> {
    let mut parts = line.split('"');
    let key = parts.nth(1)?;
    let value = parts.nth(1)?;
    Some((key, value.replace("\\\\", "\\")))
}

/// Library folders listed in libraryfolders.vdf. Old files use a number instead of "path" as the key.
fn library_paths(text: &str) -> Vec<PathBuf> {
    text.lines()
        .filter_map(pair)
        .filter(|(key, value)| {
            *key == "path" || (key.parse::<u32>().is_ok() && value.contains(['/', '\\']))
        })
        .map(|(_, value)| PathBuf::from(value))
        .collect()
}

fn game_in_library(library: &Path, game: Game, app_id: u32, usual_name: &str) -> Option<PathBuf> {
    let apps = library.join("steamapps");
    let installed = std::fs::read_to_string(apps.join(format!("appmanifest_{app_id}.acf")))
        .ok()
        .and_then(|text| {
            text.lines()
                .filter_map(pair)
                .find(|(key, _)| *key == "installdir")
                .map(|(_, value)| value)
        });
    [installed.as_deref(), Some(usual_name)]
        .into_iter()
        .flatten()
        .map(|name| apps.join("common").join(name))
        .find(|folder| detect_game_folder(folder) == Some(game))
}

/// Games installed in any library of the given Steam folders.
pub fn find_games_in(steam_folders: &[PathBuf]) -> Vec<(Game, PathBuf)> {
    let mut libraries: Vec<PathBuf> = Vec::new();
    for steam in steam_folders {
        libraries.push(steam.clone());
        for file in ["steamapps/libraryfolders.vdf", "config/libraryfolders.vdf"] {
            if let Ok(text) = std::fs::read_to_string(steam.join(file)) {
                libraries.extend(library_paths(&text));
            }
        }
    }
    GAMES
        .into_iter()
        .filter_map(|(game, app_id, name)| {
            libraries
                .iter()
                .find_map(|library| game_in_library(library, game, app_id, name))
                .map(|folder| (game, folder))
        })
        .collect()
}

#[cfg(not(windows))]
fn steam_folders() -> Vec<PathBuf> {
    let Some(home) = dirs::home_dir() else {
        return Vec::new();
    };
    [
        ".local/share/Steam",
        ".steam/steam",
        ".steam/root",
        ".var/app/com.valvesoftware.Steam/.local/share/Steam",
        "snap/steam/common/.local/share/Steam",
    ]
    .iter()
    .map(|folder| home.join(folder))
    .collect()
}

#[cfg(windows)]
fn steam_folders() -> Vec<PathBuf> {
    use std::os::windows::process::CommandExt;
    const CREATE_NO_WINDOW: u32 = 0x0800_0000;
    let registry = std::process::Command::new("reg")
        .args(["query", r"HKCU\Software\Valve\Steam", "/v", "SteamPath"])
        .creation_flags(CREATE_NO_WINDOW)
        .output()
        .ok()
        .and_then(|output| registry_value(&String::from_utf8_lossy(&output.stdout)));
    let programs = ["ProgramFiles(x86)", "ProgramFiles"]
        .into_iter()
        .filter_map(std::env::var_os)
        .map(|folder| PathBuf::from(folder).join("Steam"));
    registry.into_iter().chain(programs).collect()
}

/// The path in the output of `reg query`.
#[cfg(windows)]
fn registry_value(output: &str) -> Option<PathBuf> {
    let value = output.lines().find_map(|line| line.split_once("REG_SZ"))?.1.trim();
    (!value.is_empty()).then(|| PathBuf::from(value))
}

pub fn find_games() -> Vec<(Game, PathBuf)> {
    find_games_in(&steam_folders())
}

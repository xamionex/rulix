//! The mods are part of the app, so an app always brings the mods that fit to it. This installs and updates them.

use sas_parser::Game;
use std::path::{Path, PathBuf};

pub const VERSION: &str = env!("CARGO_PKG_VERSION");

/// `dotnet build` of a mod puts the finished file there.
const SAS1: &[u8] = include_bytes!("../mods/dist/amione.SaS1Rulix.dll");
const SAS2: &[u8] = include_bytes!("../mods/dist/amione.SaS2Rulix.dll");

#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub enum ModState {
    NoBepInEx,
    Missing,
    Old,
    #[default]
    Ready,
    /// The mod came from a newer app than this one.
    Newer,
}

fn dll(game: Game) -> &'static [u8] {
    match game {
        Game::Sas1 => SAS1,
        Game::Sas2 => SAS2,
    }
}

pub fn mod_name(game: Game) -> &'static str {
    match game {
        Game::Sas1 => "SaS1Rulix",
        Game::Sas2 => "SaS2Rulix",
    }
}

/// Where players get the BepInEx that fits to the game.
pub fn bepinex_page(game: Game) -> &'static str {
    match game {
        Game::Sas1 => "https://www.nexusmods.com/saltandsanctuary/mods/109",
        Game::Sas2 => "https://www.nexusmods.com/saltandsacrifice/mods/43",
    }
}

pub fn state(game_folder: &Path, game: Game) -> ModState {
    if !game_folder.join("BepInEx/core/BepInEx.Core.dll").is_file() {
        return ModState::NoBepInEx;
    }
    let versions: Vec<_> = installed(game_folder, game).iter().map(|path| std::fs::read(path).map(|d| file_version(&d)).unwrap_or_default()).collect();
    let app = numbers(VERSION);
    match versions.iter().min() {
        None => ModState::Missing,
        Some(oldest) if *oldest < app => ModState::Old,
        Some(oldest) if *oldest > app => ModState::Newer,
        Some(_) => ModState::Ready,
    }
}

/// Install the mod, or replace every copy of it that is already there.
pub fn install(game_folder: &Path, game: Game) -> Result<(), String> {
    let mut targets = installed(game_folder, game);
    if targets.is_empty() {
        targets.push(plugins(game_folder).join(mod_name(game)).join(file_name(game)));
    }
    for target in targets {
        // BepInEx only loads files that end in dll, so a half written file is never used.
        let part = target.with_extension("part");
        let write = || {
            if let Some(folder) = target.parent() {
                std::fs::create_dir_all(folder)?;
            }
            std::fs::write(&part, dll(game))?;
            std::fs::rename(&part, &target)
        };
        write().map_err(|error| {
            let _ = std::fs::remove_file(&part);
            format!("Could not write the mod to {}: {error}. Close the game and try again.", target.display())
        })?;
    }
    Ok(())
}

fn plugins(game_folder: &Path) -> PathBuf {
    game_folder.join("BepInEx").join("plugins")
}

fn file_name(game: Game) -> String {
    format!("amione.{}.dll", mod_name(game))
}

/// Every copy of the mod. BepInEx looks into all folders below plugins, and mod managers use their own names for them.
fn installed(game_folder: &Path, game: Game) -> Vec<PathBuf> {
    let name = file_name(game);
    let mut found = Vec::new();
    let mut folders = vec![(plugins(game_folder), 0)];
    while let Some((folder, depth)) = folders.pop() {
        for entry in std::fs::read_dir(folder).into_iter().flatten().flatten() {
            let path = entry.path();
            if path.is_dir() {
                if depth < 5 {
                    folders.push((path, depth + 1));
                }
            } else if entry.file_name().to_string_lossy().eq_ignore_ascii_case(&name) {
                found.push(path);
            }
        }
    }
    found
}

/// The version that is written into a dll. Empty when there is none, which counts as the oldest.
fn file_version(dll: &[u8]) -> Vec<u32> {
    let key: Vec<u8> = "FileVersion\0".encode_utf16().flat_map(u16::to_le_bytes).collect();
    let Some(start) = dll.windows(key.len()).position(|part| part == key) else {
        return Vec::new();
    };
    let text: String = dll[start + key.len()..]
        .chunks_exact(2)
        .map(|pair| u16::from_le_bytes([pair[0], pair[1]]))
        .skip_while(|letter| *letter == 0)
        .take_while(|letter| *letter != 0)
        .take(40)
        .filter_map(|letter| char::from_u32(letter.into()))
        .collect();
    numbers(&text)
}

/// The first three numbers of a version, so 0.2.0 and 0.2.0.0 are the same.
pub fn numbers(version: &str) -> Vec<u32> {
    let mut numbers: Vec<u32> = version.trim_start_matches('v').split('.').map_while(|part| part.parse().ok()).take(3).collect();
    if !numbers.is_empty() {
        numbers.resize(3, 0);
    }
    numbers
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn built_in_mods_fit_to_the_app() {
        let nodes = include_bytes!("../nodes.json");
        for game in [Game::Sas1, Game::Sas2] {
            let help = "build both mods again with dotnet build";
            assert_eq!(file_version(dll(game)), numbers(VERSION), "{help}");
            assert!(dll(game).windows(nodes.len()).any(|part| part == nodes), "old nodes.json, {help}");
        }
    }

    #[test]
    fn mods_are_installed_and_updated() {
        let game = std::env::temp_dir().join(format!("rulix-mods-{}", std::process::id()));
        std::fs::create_dir_all(game.join("BepInEx/core")).unwrap();
        assert_eq!(state(&game, Game::Sas1), ModState::NoBepInEx);
        std::fs::write(game.join("BepInEx/core/BepInEx.Core.dll"), "").unwrap();
        assert_eq!(state(&game, Game::Sas1), ModState::Missing);
        install(&game, Game::Sas1).unwrap();
        assert_eq!(state(&game, Game::Sas1), ModState::Ready);
        assert_eq!(state(&game, Game::Sas2), ModState::Missing);

        let place = game.join("BepInEx/plugins/SaS1Rulix/amione.SaS1Rulix.dll");
        let manager = game.join("BepInEx/plugins/some manager/Amione.SaS1Rulix.dll");
        std::fs::remove_file(&place).unwrap();
        std::fs::create_dir_all(manager.parent().unwrap()).unwrap();
        std::fs::write(&manager, "no version").unwrap();
        assert_eq!(state(&game, Game::Sas1), ModState::Old);
        install(&game, Game::Sas1).unwrap();
        assert_eq!(state(&game, Game::Sas1), ModState::Ready);
        assert!(!place.exists(), "a copy of a mod manager is replaced, not doubled");

        let newer: Vec<u8> = "FileVersion\0\u{0}99.0.0.0\0".encode_utf16().flat_map(u16::to_le_bytes).collect();
        std::fs::write(&manager, newer).unwrap();
        assert_eq!(state(&game, Game::Sas1), ModState::Newer);
        std::fs::remove_dir_all(&game).unwrap();
    }

    #[test]
    fn versions_compare_as_numbers() {
        assert_eq!(numbers("v0.2"), numbers("0.2.0.0"));
        assert!(numbers("0.10.0") > numbers("0.9.9"));
        assert!(numbers("nonsense") < numbers("0.0.1"));
    }
}

//! The rules of one game. The file is in the BepInEx config folder, so the mod finds it without the app.

use crate::catalog::game_key;
use crate::config::write_file;
use crate::share::{SharedRule, same};
use sas_parser::Game;
use sas_ui::script::graph::{GraphScript, fill_defaults, node_for_event};
use sas_ui::script::api;
use serde::{Deserialize, Serialize};
use std::path::{Path, PathBuf};

pub const FILE_VERSION: u32 = 1;

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
pub struct Rule {
    pub id: String,
    pub name: String,
    pub enabled: bool,
    pub script: GraphScript,
}

#[derive(Clone, Debug, Default, PartialEq, Serialize, Deserialize)]
pub struct RuleFile {
    #[serde(default)]
    pub version: u32,
    #[serde(default)]
    pub rules: Vec<Rule>,
}

pub fn mod_folder(game_folder: &Path) -> PathBuf {
    game_folder.join("BepInEx").join("config").join("Rulix")
}

fn file_path(game_folder: &Path) -> PathBuf {
    mod_folder(game_folder).join("rules.json")
}

impl RuleFile {
    /// A missing file is an empty list. A broken file is an error, so it is never overwritten by accident.
    pub fn load(game_folder: &Path) -> Result<Self, String> {
        let path = file_path(game_folder);
        match std::fs::read_to_string(&path) {
            Ok(text) => {
                let file: Self = serde_json::from_str(&text).map_err(|e| format!("Could not read {}: {e}", path.display()))?;
                if file.version > FILE_VERSION {
                    return Err("These rules were made with a newer version of Rulix".to_string());
                }
                Ok(file)
            }
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => Ok(Self::default()),
            Err(e) => Err(format!("Could not read {}: {e}", path.display())),
        }
    }

    /// The rules as the mod needs them, with every default written out.
    pub fn for_game(&self) -> Self {
        let mut file = self.clone();
        file.version = FILE_VERSION;
        for rule in &mut file.rules {
            fill_defaults(&mut rule.script);
        }
        file
    }

    pub fn save(&self, game_folder: &Path) -> Result<(), String> {
        let text = serde_json::to_string_pretty(&self.for_game()).map_err(|e| e.to_string())?;
        write_file(&file_path(game_folder), &text)
    }

    pub fn add(&mut self, name: &str, script: GraphScript) -> String {
        let number = (1..).find(|n| !self.rules.iter().any(|r| r.id == format!("rule{n}"))).unwrap_or_default();
        let id = format!("rule{number}");
        self.rules.push(Rule {
            id: id.clone(),
            name: name.to_string(),
            enabled: true,
            script: GraphScript {
                id: id.clone(),
                name: name.to_string(),
                ..script
            },
        });
        id
    }
}

impl RuleFile {
    /// Add rules from a friend and return the first one. A rule that is already here is switched on instead of added again.
    /// With `only` every other rule is switched off, so both players end up with the same rules.
    pub fn add_shared(&mut self, shared: &[SharedRule], only: bool) -> Option<String> {
        let mut ids = Vec::new();
        for rule in shared {
            let old = self.rules.iter_mut().find(|r| !ids.contains(&r.id) && same(&r.script, &rule.script));
            ids.push(match old {
                Some(old) => {
                    old.enabled = true;
                    old.id.clone()
                }
                None => self.add(&rule.name, rule.script.clone()),
            });
        }
        if only {
            self.rules.iter_mut().for_each(|r| r.enabled = ids.contains(&r.id));
        }
        ids.into_iter().next()
    }
}

/// A ready-made rule to start from.
#[derive(Clone, Debug, Deserialize)]
pub struct Example {
    pub name: String,
    pub doc: String,
    /// The part of the Examples menu it is in.
    pub group: String,
    /// Games it is made for. Missing means both. Effects have other numbers in each game, so rules with them come in two versions.
    games: Option<Vec<String>>,
    pub script: GraphScript,
}

/// The examples for this game, in the order of the menu.
pub fn examples(game: Game) -> Vec<Example> {
    let mut examples: Vec<Example> = serde_json::from_str(include_str!("../examples.json")).expect("examples.json is valid");
    examples.retain(|e| e.games.as_ref().is_none_or(|games| games.iter().any(|g| g == game_key(game))));
    examples
}

/// A new rule starts with On Kill, the most common starter.
pub fn starter_script() -> GraphScript {
    let mut script = GraphScript::default();
    if let Some(event) = api::event_def("on_kill") {
        let mut node = node_for_event(event);
        node.pos = [40.0, 40.0];
        script.graph.add_node(node);
    }
    script
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::catalog::keep_game;

    #[test]
    fn shared_rules_are_added_once() {
        let _active = keep_game(Game::Sas1);
        let mut file = RuleFile::default();
        let examples = examples(Game::Sas1);
        file.add("Mine", examples[0].script.clone());
        file.add("Other", examples[1].script.clone());
        file.rules[0].enabled = false;
        let shared: Vec<_> = [&examples[0], &examples[2]]
            .map(|e| SharedRule {
                name: e.name.clone(),
                script: e.script.clone(),
            })
            .into();
        assert_eq!(file.add_shared(&shared, false).as_deref(), Some("rule1"));
        assert_eq!(file.rules.iter().map(|r| r.enabled).collect::<Vec<_>>(), [true, true, true]);
        file.add_shared(&shared, true);
        assert_eq!(file.rules.iter().map(|r| r.enabled).collect::<Vec<_>>(), [true, false, true]);
        assert_eq!(file.rules[0].name, "Mine");
    }

    #[test]
    fn rules_round_trip_and_ids_stay_unique() {
        let dir = std::env::temp_dir().join(format!("rulix-rules-{}", std::process::id()));
        assert_eq!(RuleFile::load(&dir).unwrap(), RuleFile::default());
        let mut file = RuleFile::default();
        assert_eq!(file.add("One", GraphScript::default()), "rule1");
        assert_eq!(file.add("Two", GraphScript::default()), "rule2");
        file.rules.remove(0);
        assert_eq!(file.add("Three", GraphScript::default()), "rule1");
        file.save(&dir).unwrap();
        assert_eq!(RuleFile::load(&dir).unwrap(), file.for_game());
        std::fs::write(file_path(&dir), "{ broken").unwrap();
        assert!(RuleFile::load(&dir).is_err());
        std::fs::remove_dir_all(&dir).unwrap();
    }
}

//! Rules as a short text that can be sent to a friend.
//! A code is the mark, then compressed JSON in letters that chats leave alone.

use crate::catalog::game_key;
use crate::rules::Rule;
use base64::Engine;
use base64::engine::general_purpose::URL_SAFE_NO_PAD;
use flate2::Compression;
use flate2::read::ZlibDecoder;
use flate2::write::ZlibEncoder;
use sas_parser::Game;
use sas_ui::script::graph::{GraphScript, fill_defaults};
use serde::{Deserialize, Serialize};
use std::io::{Read, Write};

const MARK: &str = "RULIX1-";
/// Codes come from strangers, so a tiny code must not unpack into gigabytes.
const MAX_JSON: u64 = 4 * 1024 * 1024;
const MAX_RULES: usize = 500;
const MAX_NAME: usize = 100;

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
pub struct SharedRule {
    pub name: String,
    pub script: GraphScript,
}

#[derive(Serialize, Deserialize)]
struct Package {
    game: String,
    rules: Vec<SharedRule>,
}

#[derive(Clone, Debug, PartialEq)]
pub struct Shared {
    pub game: Game,
    pub rules: Vec<SharedRule>,
}

pub fn encode<'a>(game: Game, rules: impl Iterator<Item = &'a Rule>) -> Result<String, String> {
    let rules = rules
        .map(|rule| {
            let mut script = rule.script.clone();
            fill_defaults(&mut script);
            script.id.clear();
            script.name.clear();
            for pos in positions(&mut script) {
                *pos = pos.map(f32::round);
            }
            SharedRule {
                name: rule.name.clone(),
                script,
            }
        })
        .collect();
    let package = Package {
        game: game_key(game).to_string(),
        rules,
    };
    let json = serde_json::to_vec(&package).map_err(|e| e.to_string())?;
    let mut encoder = ZlibEncoder::new(Vec::new(), Compression::best());
    encoder.write_all(&json).map_err(|e| e.to_string())?;
    let packed = encoder.finish().map_err(|e| e.to_string())?;
    Ok(format!("{MARK}{}", URL_SAFE_NO_PAD.encode(packed)))
}

/// Reads a code out of pasted text. Chats like to add quotes, line breaks and words around it.
pub fn decode(text: &str) -> Result<Shared, String> {
    let Some((_, rest)) = text.split_once(MARK) else {
        return Err(format!("This is not a Rulix code. It has to start with {MARK}"));
    };
    let is_letter = |c: char| c.is_ascii_alphanumeric() || c == '-' || c == '_';
    let damaged = || "The code is damaged or a part is missing. Copy it again.".to_string();
    // Words after the code would look like a part of it, so only a line break may split a code.
    let mut code = String::new();
    for line in rest.lines() {
        let line = line.trim();
        let end = line.find(|c| !is_letter(c)).unwrap_or(line.len());
        code.push_str(&line[..end]);
        if end < line.len() || line.is_empty() {
            break;
        }
    }
    let packed = URL_SAFE_NO_PAD.decode(code).map_err(|_| damaged())?;
    let mut json = Vec::new();
    ZlibDecoder::new(packed.as_slice()).take(MAX_JSON + 1).read_to_end(&mut json).map_err(|_| damaged())?;
    if json.len() as u64 > MAX_JSON {
        return Err("This code is too big".to_string());
    }
    let mut package: Package =
        serde_json::from_slice(&json).map_err(|_| "This code can't be read. It may be from a newer version of Rulix.".to_string())?;
    let game = [Game::Sas1, Game::Sas2]
        .into_iter()
        .find(|game| game_key(*game) == package.game)
        .ok_or("This code is for a game that Rulix does not know")?;
    if package.rules.is_empty() || package.rules.len() > MAX_RULES {
        return Err("This code has no rules or too many".to_string());
    }
    for rule in &mut package.rules {
        rule.name = rule.name.chars().filter(|c| !c.is_control()).take(MAX_NAME).collect();
        for pos in positions(&mut rule.script) {
            *pos = pos.map(|p| if p.is_finite() { p } else { 0.0 });
        }
    }
    Ok(Shared {
        game,
        rules: package.rules,
    })
}

/// Whether two scripts do the same. Names, ids and the places of nodes don't matter, like in the comparison between players.
pub fn same(a: &GraphScript, b: &GraphScript) -> bool {
    let plain = |script: &GraphScript| {
        let mut script = script.clone();
        fill_defaults(&mut script);
        script.id.clear();
        script.name.clear();
        script.graph.next_id = 0;
        script.functions.values_mut().for_each(|f| f.graph.next_id = 0);
        positions(&mut script).for_each(|pos| *pos = [0.0, 0.0]);
        script
    };
    plain(a) == plain(b)
}

fn positions(script: &mut GraphScript) -> impl Iterator<Item = &mut [f32; 2]> {
    std::iter::once(&mut script.graph)
        .chain(script.functions.values_mut().map(|f| &mut f.graph))
        .flat_map(|graph| graph.nodes.values_mut())
        .map(|node| &mut node.pos)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::catalog::keep_game;
    use crate::rules::{RuleFile, examples};

    fn file() -> RuleFile {
        let mut file = RuleFile::default();
        for example in examples(Game::Sas2) {
            file.add(&example.name, example.script);
        }
        file
    }

    #[test]
    fn codes_survive_chats_and_mean_the_same() {
        let _active = keep_game(Game::Sas2);
        let file = file();
        let code = encode(Game::Sas2, file.rules.iter()).unwrap();
        let mut wrapped = String::new();
        for (index, letter) in code.chars().enumerate() {
            if index > 0 && index % 80 == 0 {
                wrapped.push_str("\r\n");
            }
            wrapped.push(letter);
        }
        for text in [code.clone(), format!("here: `{code}` have fun"), format!("{code} have fun"), wrapped, format!("{code}\n\nhave fun")] {
            let shared = decode(&text).unwrap();
            assert_eq!(shared.game, Game::Sas2);
            assert_eq!(shared.rules.len(), file.rules.len());
            for (shared, rule) in shared.rules.iter().zip(&file.rules) {
                assert_eq!(shared.name, rule.name);
                assert!(same(&shared.script, &rule.script), "{}", rule.name);
            }
        }
        assert!(!same(&file.rules[0].script, &file.rules[1].script));
    }

    #[test]
    fn broken_codes_are_errors() {
        let code = encode(Game::Sas1, file().rules.iter()).unwrap();
        assert!(decode("").is_err());
        assert!(decode("RULIX1-").is_err());
        assert!(decode("hello there").is_err());
        assert!(decode(&code[..code.len() - 9]).is_err());
        assert!(decode(&code.replacen(&code[40..44], "AAAA", 1)).is_err());
        let mut bomb = ZlibEncoder::new(Vec::new(), Compression::best());
        bomb.write_all(&vec![b' '; MAX_JSON as usize + 10]).unwrap();
        let bomb = format!("{MARK}{}", URL_SAFE_NO_PAD.encode(bomb.finish().unwrap()));
        assert_eq!(decode(&bomb), Err("This code is too big".to_string()));
    }
}

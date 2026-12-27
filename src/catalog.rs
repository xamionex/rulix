//! The nodes on offer, read from the same `nodes.json` that the mods use.

use sas_parser::Game;
use sas_ui::script::api::{ApiFn, Catalog, Choice, EventDef, ParamDef, set_catalog, set_choices};
use serde::Deserialize;
use std::sync::OnceLock;

const NODES: &str = include_str!("../nodes.json");

#[derive(Deserialize)]
struct NodeFile {
    categories: Vec<String>,
    events: Vec<Node>,
    functions: Vec<Node>,
}

#[derive(Deserialize)]
struct Node {
    name: String,
    title: String,
    category: String,
    params: Vec<Param>,
    #[serde(default)]
    outputs: Vec<String>,
    #[serde(default)]
    returns: bool,
    #[serde(default)]
    simple: bool,
    /// Games that have this node. Missing means both.
    games: Option<Vec<String>>,
    doc: String,
}

#[derive(Deserialize)]
struct Param {
    name: String,
    #[serde(rename = "type")]
    ty: String,
    default: String,
    /// Texts from before this setting existed call the function without it, and that stays allowed. Only the last settings can be optional.
    #[serde(default)]
    optional: bool,
}

/// The catalogs live as long as the app, so their texts can too.
fn text(value: String) -> &'static str {
    Box::leak(value.into_boxed_str())
}

fn texts(values: Vec<String>) -> &'static [&'static str] {
    leak(values.into_iter().map(text).collect())
}

fn leak<T>(items: Vec<T>) -> &'static [T] {
    Box::leak(items.into_boxed_slice())
}

pub fn game_key(game: Game) -> &'static str {
    match game {
        Game::Sas1 => "sas1",
        Game::Sas2 => "sas2",
    }
}

fn build(game: Game) -> Catalog {
    let file: NodeFile = serde_json::from_str(NODES).expect("nodes.json is valid");
    let mut unavailable = Vec::new();
    let mut supported = |node: &Node| {
        let ok = node.games.as_ref().is_none_or(|games| games.iter().any(|g| g == game_key(game)));
        if !ok {
            let message = format!("{} does not exist in {}", node.title, game.label());
            unavailable.push((text(node.name.clone()), text(message)));
        }
        ok
    };
    let params = |params: Vec<Param>| {
        leak(
            params
                .into_iter()
                .map(|p| ParamDef {
                    name: text(p.name),
                    ty: text(p.ty),
                    default: text(p.default),
                })
                .collect(),
        )
    };
    let events = leak(
        file.events
            .into_iter()
            .filter(&mut supported)
            .map(|node| EventDef {
                name: text(node.name),
                title: text(node.title),
                category: text(node.category),
                params: params(node.params),
                outputs: texts(node.outputs),
                doc: text(node.doc),
            })
            .collect(),
    );
    let functions = leak(
        file.functions
            .into_iter()
            .filter(&mut supported)
            .map(|node| {
                let names: Vec<_> = node.params.iter().map(|p| p.name.as_str()).collect();
                ApiFn {
                    signature: text(format!("{}({})", node.name, names.join(", "))),
                    min_args: node.params.iter().filter(|p| !p.optional).count(),
                    max_args: names.len(),
                    returns_value: node.returns,
                    category: text(node.category),
                    name: text(node.name),
                    doc: text(node.doc),
                    simple: node.simple,
                    title: text(node.title),
                    params: params(node.params),
                }
            })
            .collect(),
    );
    Catalog {
        standalone: true,
        functions,
        events,
        categories: texts(file.categories),
        unavailable: leak(unavailable),
    }
}

/// Offer the nodes of this game in the editor.
pub fn use_game(game: Game) {
    static CATALOGS: OnceLock<[Catalog; 2]> = OnceLock::new();
    let [sas1, sas2] = CATALOGS.get_or_init(|| [build(Game::Sas1), build(Game::Sas2)]);
    set_catalog(match game {
        Game::Sas1 => sas1,
        Game::Sas2 => sas2,
    });
    // The lists of the last game are wrong now. The running game sends its own when it connects.
    for ty in ["monster", "sound", "buff", "item"] {
        set_choices(ty, Vec::new());
    }
    set_who(&[]);
    set_any_item(&[]);
    set_choices("key", keys());
    set_choices("button", buttons());
}

/// Tests run side by side but share the active catalog. Those that need one hold on to this until they are done.
#[cfg(test)]
pub fn keep_game(game: Game) -> std::sync::MutexGuard<'static, ()> {
    static IN_USE: std::sync::Mutex<()> = std::sync::Mutex::new(());
    let guard = IN_USE.lock().unwrap_or_else(std::sync::PoisonError::into_inner);
    use_game(game);
    guard
}

/// "Who" settings take a group or one kind of monster.
pub fn set_who(monsters: &[Choice]) {
    let groups = [("anyone", "Anyone"), ("player", "Players"), ("enemy", "Enemies"), ("boss", "Bosses")];
    let groups = groups.map(|(value, label)| Choice {
        value: text_literal(value),
        label: label.to_string(),
    });
    set_choices("who", groups.into_iter().chain(monsters.iter().cloned()).collect());
}

/// Settings that take one item or all of them.
pub fn set_any_item(items: &[Choice]) {
    let anything = Choice {
        value: text_literal("anything"),
        label: "Anything".to_string(),
    };
    set_choices("any_item", std::iter::once(anything).chain(items.iter().cloned()).collect());
}

/// Picker values are script text, so names are quoted.
pub fn text_literal(text: &str) -> String {
    sas_ui::script::format::format_expr(&sas_ui::script::ast::Expr::Str { value: text.to_string() })
}

fn keys() -> Vec<Choice> {
    let letters = ('A'..='Z').map(|c| (c.to_string(), c.to_string()));
    let digits = (0..=9).map(|d| (format!("D{d}"), d.to_string()));
    let numpad = (0..=9).map(|d| (format!("NumPad{d}"), format!("Numpad {d}")));
    let function = (1..=12).map(|n| (format!("F{n}"), format!("F{n}")));
    let named = ["Space", "Enter", "Tab", "LeftShift", "LeftControl", "LeftAlt", "Up", "Down", "Left", "Right"];
    let named = named.map(|n| (n.to_string(), n.to_string()));
    let none = std::iter::once(("none".to_string(), "None".to_string()));
    none.chain(letters)
        .chain(digits)
        .chain(function)
        .chain(numpad)
        .chain(named)
        .map(|(value, label)| Choice {
            value: text_literal(&value),
            label,
        })
        .collect()
}

/// Controller buttons with the names of both big controllers. The sticks come first, because the games use them the least.
fn buttons() -> Vec<Choice> {
    let buttons = [
        ("none", "None"),
        ("R3", "R3, press the right stick"),
        ("L3", "L3, press the left stick"),
        ("L3+R3", "L3 and R3 together"),
        ("A", "A or Cross"),
        ("B", "B or Circle"),
        ("X", "X or Square"),
        ("Y", "Y or Triangle"),
        ("LB", "LB or L1"),
        ("RB", "RB or R1"),
        ("LT", "LT or L2"),
        ("RT", "RT or R2"),
        ("Start", "Start or Options"),
        ("Back", "Back or Share"),
        ("Up", "D-pad up"),
        ("Down", "D-pad down"),
        ("Left", "D-pad left"),
        ("Right", "D-pad right"),
    ];
    let choice = |(value, label): (&str, &str)| Choice {
        value: text_literal(value),
        label: label.to_string(),
    };
    buttons.map(choice).into()
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::keys::UsedKeys;
    use crate::rules::{RuleFile, examples};
    use sas_ui::script::ast::Expr;
    use sas_ui::script::graph::{GraphScript, NodeKind, default_node_for_kind, fill_defaults, node_for_event};
    use sas_ui::script::graph_validate::validate_graph_script;
    use sas_ui::script::{api, parse_expr_text};
    use std::collections::{BTreeMap, HashSet};

    /// A new node doesn't have its settings written down yet, but the game starts it with the default key.
    fn default_keys_are_compared() {
        let mut file = RuleFile::default();
        for name in ["One", "Two"] {
            let mut script = GraphScript::default();
            script.graph.add_node(node_for_event(api::event_def("key_pressed").unwrap()));
            file.add(name, script);
        }
        assert_eq!(UsedKeys::default().conflicts(&file.rules[0], &file.rules), ["Key K also starts the rule Two."]);
    }

    /// The mod only knows these names.
    fn examples_use_keys_from_the_lists(game: Game) {
        for example in examples(game) {
            for node in example.script.graph.nodes.values().filter(|n| n.event_name() == Some("key_pressed")) {
                for (port, ty) in [("arg0", "key"), ("arg1", "button")] {
                    let Expr::Str { value } = &node.inputs[port] else { panic!("{}: {ty} is not a fixed text", example.name) };
                    assert!(api::choices(ty).unwrap().iter().any(|c| c.value == text_literal(value)), "{}: there is no {ty} {value}", example.name);
                }
            }
        }
    }

    /// A call inside a text doesn't get new settings, so it has to work without them.
    fn old_texts_still_work() {
        for (text, ok) in [("nearest_enemy(1, 2)", true), ("nearest_enemy(1, 2, true)", true), ("nearest_enemy(1)", false)] {
            let mut wait = default_node_for_kind(NodeKind::Wait);
            wait.inputs.insert("seconds".to_string(), parse_expr_text(text).unwrap());
            let mut script = GraphScript::default();
            script.graph.add_node(wait);
            assert_eq!(validate_graph_script(&script).is_empty(), ok, "{text}");
        }
        // Only the number of settings is compared, so an optional one can't come before the others.
        let file: NodeFile = serde_json::from_str(NODES).unwrap();
        for node in file.functions {
            assert!(node.params.is_sorted_by_key(|p| p.optional), "{} has an optional setting before the others", node.name);
        }
    }

    #[test]
    fn nodes_and_fixtures_are_valid_for_both_games() {
        let fixtures: BTreeMap<String, GraphScript> = serde_json::from_str(include_str!("../tests/fixtures.json")).unwrap();
        for game in [Game::Sas1, Game::Sas2] {
            let _active = keep_game(game);
            let catalog = api::catalog();
            let mut names = HashSet::new();
            for name in catalog.functions.iter().map(|f| f.name).chain(catalog.events.iter().map(|e| e.name)) {
                assert!(names.insert(name), "{name} exists twice");
            }
            for func in catalog.functions {
                assert!(catalog.categories.contains(&func.category), "{} has no category", func.name);
            }
            let params = catalog.functions.iter().map(|f| (f.name, f.params));
            for (name, params) in params.chain(catalog.events.iter().map(|e| (e.name, e.params))) {
                for param in params {
                    assert!(parse_expr_text(param.default).is_ok(), "default of {name}.{}", param.name);
                }
            }
            // Rules from before a setting existed get it with its default. Hits only have types of damage in Sanctuary.
            let mut old = GraphScript::default();
            for (event, added) in [("on_kill", Some(true)), ("on_deal_damage", Some(false)), ("before_damage", (game == Game::Sas1).then_some(false))] {
                let mut node = node_for_event(api::event_def(event).unwrap());
                node.inputs.insert("arg0".to_string(), Expr::Str { value: "boss".to_string() });
                old.graph = Default::default();
                let id = old.graph.add_node(node);
                fill_defaults(&mut old);
                assert_eq!(old.graph.nodes[&id].inputs["arg0"], Expr::Str { value: "boss".to_string() });
                assert_eq!(old.graph.nodes[&id].inputs.get("arg1"), added.map(|value| Expr::Bool { value }).as_ref());
            }
            old_texts_still_work();
            // And rules from before there were controller buttons don't get one.
            let mut key = node_for_event(api::event_def("key_pressed").unwrap());
            key.inputs.insert("arg0".to_string(), Expr::Str { value: "G".to_string() });
            old.graph = Default::default();
            let id = old.graph.add_node(key);
            fill_defaults(&mut old);
            assert_eq!(old.graph.nodes[&id].inputs["arg1"], Expr::Str { value: "none".to_string() });
            default_keys_are_compared();
            examples_use_keys_from_the_lists(game);
            let examples = examples(game).into_iter().map(|e| (e.name, e.script));
            for (name, script) in fixtures.clone().into_iter().chain(examples) {
                let errors = validate_graph_script(&script);
                assert!(errors.is_empty(), "{name}: {errors:?}");
            }
        }
    }
}

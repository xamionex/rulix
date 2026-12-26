//! Finds rules that start on a key or button which something else uses too.
//! The mod in the game knows the controls of the game and the keys of the other mods. It sends them, and keeps them in `keys.json` for the next time.

use crate::rules::{Rule, mod_folder};
use sas_ui::script::ast::Expr;
use sas_ui::script::graph::default_input_expr;
use serde::Deserialize;
use std::collections::BTreeSet;
use std::path::Path;

/// A key or button that the game or another mod reacts to.
#[derive(Clone, Debug, Default, Deserialize)]
#[serde(default)]
pub struct UsedKey {
    key: String,
    button: String,
    /// What it does. Empty when the mod only found the key in the code of another mod, so it may do nothing.
    what: String,
    by: String,
}

#[derive(Clone, Debug, Default, Deserialize)]
pub struct UsedKeys {
    #[serde(default)]
    used: Vec<UsedKey>,
}

impl UsedKeys {
    /// The keys from the last time the game ran. None when it never ran with this mod.
    pub fn load(game_folder: &Path) -> Self {
        let text = std::fs::read_to_string(mod_folder(game_folder).join("keys.json"));
        text.ok().and_then(|text| serde_json::from_str(&text).ok()).unwrap_or_default()
    }

    /// What else happens when the player starts this rule, one line for each.
    pub fn conflicts(&self, rule: &Rule, rules: &[Rule]) -> Vec<String> {
        let mut found = BTreeSet::new();
        for (device, mine) in inputs(rule) {
            let others = rules.iter().filter(|r| r.enabled && r.id != rule.id);
            let same = others.filter(|r| inputs(r).iter().any(|(d, theirs)| *d == device && parts(theirs) == parts(&mine)));
            found.extend(same.map(|other| format!("{device} {mine} also starts the rule {}.", other.name)));
            found.extend(self.used.iter().filter_map(|used| used.clash(device, &mine)));
        }
        found.into_iter().collect()
    }

    /// The same for the key that switches all rules off and on, which is a setting of our own mod.
    pub fn switch_conflicts(&self, mod_name: &str) -> Vec<String> {
        let (ours, others): (Vec<_>, Vec<_>) = self.used.iter().partition(|u| u.by == mod_name);
        ours.iter().flat_map(|own| others.iter().filter_map(|used| used.clash(KEY, &own.key))).collect()
    }
}

const KEY: &str = "Key";
const BUTTON: &str = "Button";

impl UsedKey {
    /// The warning when pressing `mine` also presses this one.
    /// A bigger combo that contains `mine` is no problem, because the mod waits until it can't follow any more.
    fn clash(&self, device: &str, mine: &str) -> Option<String> {
        let theirs = if device == KEY { &self.key } else { &self.button };
        let (mine_parts, their_parts) = (parts(mine), parts(theirs));
        if their_parts.is_empty() || !mine_parts.is_superset(&their_parts) {
            return None;
        }
        let UsedKey { what, by, .. } = self;
        Some(match (mine_parts == their_parts, what.is_empty()) {
            (true, false) => format!("{device} {mine} is also \"{what}\" in {by}."),
            (true, true) => format!("{device} {mine} may be used by {by}."),
            (false, false) => format!("{device} {mine} includes {theirs}, which is \"{what}\" in {by}."),
            (false, true) => format!("{device} {mine} includes {theirs}, which may be used by {by}."),
        })
    }
}

/// The keys and buttons that start this rule. Only fixed texts count, because anything else is only known while the rule runs.
fn inputs(rule: &Rule) -> Vec<(&'static str, String)> {
    let nodes = rule.script.graph.nodes.values().filter(|n| n.event_name() == Some("key_pressed"));
    let settings = nodes.flat_map(|node| {
        // A node that was just added has no settings of its own yet.
        [(KEY, "arg0"), (BUTTON, "arg1")].map(|(device, port)| (device, default_input_expr(node, port, &rule.script.functions)))
    });
    settings
        .filter_map(|(device, setting)| match setting {
            Expr::Str { value } if !parts(&value).is_empty() => Some((device, value)),
            _ => None,
        })
        .collect()
}

/// The names in a combo like `L3+R3`. The order doesn't matter, and mods don't care which of the two Shift keys is pressed.
fn parts(combo: &str) -> BTreeSet<String> {
    let names = combo.split('+').map(|name| name.trim().to_lowercase()).filter(|name| !name.is_empty() && name != "none");
    names
        .map(|name| match name.as_str() {
            "leftshift" | "rightshift" => "shift".to_string(),
            "leftcontrol" | "rightcontrol" => "ctrl".to_string(),
            "leftalt" | "rightalt" => "alt".to_string(),
            // The number keys have two names.
            digit if digit.len() == 1 && digit.starts_with(|c: char| c.is_ascii_digit()) => format!("d{digit}"),
            _ => name,
        })
        .collect()
}

#[cfg(test)]
mod tests {
    use super::*;
    use sas_ui::script::graph::{GraphNode, GraphScript, NodeKind};

    fn rule(id: &str, key: &str, button: &str) -> Rule {
        let mut script = GraphScript::default();
        let text = |value: &str| Expr::Str { value: value.to_string() };
        script.graph.add_node(GraphNode {
            kind: NodeKind::Event,
            function: "key_pressed".to_string(),
            inputs: [("arg0".to_string(), text(key)), ("arg1".to_string(), text(button))].into(),
            ..Default::default()
        });
        Rule { id: id.to_string(), name: id.to_string(), enabled: true, script }
    }

    fn used() -> UsedKeys {
        serde_json::from_str(
            r#"{"type": "keys", "used": [
                {"key": "LeftAlt", "button": "L3", "what": "Sprint", "by": "the game"},
                {"key": "Shift+T", "button": "L3+Y", "what": "Teleport To Partner", "by": "SaS2Tweaks"},
                {"key": "F4", "button": "R3+L3", "what": "Toggle Freecam", "by": "SaS2DevTools"},
                {"key": "F8", "button": "R3+Right", "what": "Zoom In", "by": "SaS2DevTools"},
                {"key": "F8", "button": "", "what": "Switch Key", "by": "SaS2Rulix"},
                {"key": "D1", "button": "", "what": "", "by": "SnsMapMod"}
            ]}"#,
        )
        .unwrap()
    }

    fn conflicts(key: &str, button: &str) -> Vec<String> {
        used().conflicts(&rule("Mine", key, button), &[])
    }

    #[test]
    fn keys_of_the_game_and_of_mods_are_found() {
        assert_eq!(conflicts("J", "L3"), [r#"Button L3 is also "Sprint" in the game."#]);
        assert_eq!(
            conflicts("H", "L3+R3"),
            [r#"Button L3+R3 includes L3, which is "Sprint" in the game."#, r#"Button L3+R3 is also "Toggle Freecam" in SaS2DevTools."#],
        );
        assert_eq!(conflicts("1", ""), ["Key 1 may be used by SnsMapMod."]);
        assert_eq!(conflicts("RightShift+T", "none"), [r#"Key RightShift+T is also "Teleport To Partner" in SaS2Tweaks."#]);
    }

    #[test]
    fn free_keys_and_parts_of_a_bigger_combo_are_fine() {
        assert!(conflicts("T", "R3").is_empty(), "Shift+T and R3+Right are bigger, so the mod keeps them apart");
        assert!(conflicts("none", "none").is_empty());
        assert!(conflicts("", "").is_empty());
        assert!(conflicts("Y", "").is_empty(), "the button Y is not the key Y");
    }

    #[test]
    fn two_rules_on_one_key_are_found() {
        let mut other = rule("Other", "T", "R3");
        let rules = [rule("Mine", "T", "none"), other.clone()];
        assert_eq!(UsedKeys::default().conflicts(&rules[0], &rules), ["Key T also starts the rule Other."]);
        let both = rule("Mine", "T", "R3");
        assert_eq!(UsedKeys::default().conflicts(&both, &rules), ["Button R3 also starts the rule Other.", "Key T also starts the rule Other."]);
        other.enabled = false;
        assert!(UsedKeys::default().conflicts(&rules[0], &[other]).is_empty(), "a rule that is off takes no key");
        assert!(UsedKeys::default().conflicts(&rule("Mine", "", "L3"), &rules).is_empty());
    }

    #[test]
    fn the_key_that_switches_the_rules_is_checked_too() {
        assert_eq!(used().switch_conflicts("SaS2Rulix"), [r#"Key F8 is also "Zoom In" in SaS2DevTools."#]);
        assert!(UsedKeys::default().switch_conflicts("SaS2Rulix").is_empty());
    }
}

//! Asks GitHub once per start whether there is a newer Rulix, if the user allowed it.

use crate::mods::{VERSION, numbers};
use std::sync::mpsc::{Receiver, channel};
use std::time::Duration;

pub const PAGE: &str = "https://github.com/xamionex/rulix/releases/latest";
const API: &str = "https://api.github.com/repos/xamionex/rulix/releases/latest";

/// The newer version arrives here, if there is one. Without internet nothing arrives.
pub fn check(ctx: egui::Context) -> Receiver<String> {
    let (send, receive) = channel();
    std::thread::spawn(move || {
        if let Some(version) = latest().filter(|v| numbers(v) > numbers(VERSION))
            && send.send(version).is_ok()
        {
            ctx.request_repaint();
        }
    });
    receive
}

fn latest() -> Option<String> {
    let config = ureq::Agent::config_builder().timeout_global(Some(Duration::from_secs(15))).build();
    let mut answer = ureq::Agent::new_with_config(config).get(API).header("User-Agent", "rulix").call().ok()?;
    let release: serde_json::Value = serde_json::from_str(&answer.body_mut().read_to_string().ok()?).ok()?;
    Some(release["tag_name"].as_str()?.trim_start_matches('v').to_string())
}

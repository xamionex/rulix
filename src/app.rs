//! The window: rules on the left, the node editor on the right, messages at the bottom.

use crate::catalog;
use crate::config::Config;
use crate::keys::UsedKeys;
use crate::link::{Link, LinkEvent};
use crate::mods::{self, ModState};
use crate::rules::{Example, Rule, RuleFile, examples, mod_folder, starter_script};
use crate::share;
use crate::steam;
use crate::update::APP;
use egui::{Color32, RichText};
use sas_parser::Game;
use sas_ui::node_editor::support::editor_visuals;
use sas_ui::node_editor::{EditorMode, LiveMark, NodeEditorState, edit_script, open_script};
use sas_ui::script::api::{Choice, set_choices};
use sas_ui::script::graph_validate::validate_graph_script;
use sas_ui::{Theme, ThemeEditorState, UPDATES, UpdateSettings, Updates, show_theme_window};
use serde_json::{Value, json};
use std::collections::{HashMap, VecDeque};

/// Typing is saved and sent when it stops for this long, in seconds.
const SAVE_DELAY: f64 = 0.4;
const MAX_LOG: usize = 500;
/// How often to look whether BepInEx or the mod were installed in the meantime, in seconds.
const MOD_CHECK: f64 = 2.0;
/// Space the buttons on the right of the top bar need. With less they get their own row, so they never cover the status.
const RIGHT_WIDTH: f32 = 430.0;

/// What the game told us about itself.
#[derive(Default)]
struct GameState {
    in_world: bool,
    on: bool,
    paused: String,
    /// Online the game of the host runs the rules for everyone.
    host_runs: bool,
    /// Version of the running mod.
    version: String,
    /// Rules the mod stopped, with the reason.
    stopped: HashMap<String, String>,
}

pub struct RulixApp {
    config: Config,
    game: Game,
    rules: RuleFile,
    /// Set when the rule file can't be read. Nothing is saved then.
    broken: Option<String>,
    selected: Option<String>,
    editor: NodeEditorState,
    link: Option<Link>,
    state: GameState,
    /// Node activity by rule and node path.
    live: HashMap<String, HashMap<String, LiveMark>>,
    log: VecDeque<String>,
    installed: ModState,
    next_mod_check: f64,
    updates: Updates,
    message: Option<String>,
    /// Good news, shown until it is closed.
    note: Option<String>,
    /// The text in the window for codes, while it is open.
    pasted: Option<String>,
    save_at: Option<f64>,
    examples: Vec<Example>,
    /// Keys of the game and of other mods, to warn about rules that use the same ones.
    used_keys: UsedKeys,
    confirm_delete: Option<String>,
    theme: Theme,
    theme_open: bool,
    theme_editor: ThemeEditorState,
}

impl RulixApp {
    pub fn new(cc: &eframe::CreationContext<'_>) -> Self {
        let mut config = Config::load();
        for (game, folder) in steam::find_games() {
            if config.game_folder(game).is_none_or(|old| steam::find_game_in(old).is_none_or(|(found, _)| found != game)) {
                config.set_game_folder(game, folder);
            }
        }
        if let Some(theme) = &config.theme {
            theme.apply(&cc.egui_ctx);
        }
        let game = if config.sas1_open { Game::Sas1 } else { Game::Sas2 };
        let updates = Updates::new(APP, config.last_version.as_deref());
        let mut app = Self {
            theme: config.theme.clone().unwrap_or_else(Theme::dark),
            config,
            game,
            rules: RuleFile::default(),
            broken: None,
            selected: None,
            editor: NodeEditorState::default(),
            link: None,
            state: GameState::default(),
            live: HashMap::new(),
            log: VecDeque::new(),
            installed: ModState::default(),
            next_mod_check: 0.0,
            updates,
            message: None,
            note: None,
            pasted: None,
            save_at: None,
            examples: Vec::new(),
            used_keys: UsedKeys::default(),
            confirm_delete: None,
            theme_open: false,
            theme_editor: ThemeEditorState::default(),
        };
        app.open_game(game, &cc.egui_ctx);
        app
    }

    fn open_game(&mut self, game: Game, ctx: &egui::Context) {
        self.save_now();
        self.game = game;
        self.config.sas1_open = game == Game::Sas1;
        self.save_config();
        catalog::use_game(game);
        self.link = None;
        self.state = GameState::default();
        self.live.clear();
        self.broken = None;
        self.rules = RuleFile::default();
        self.examples = examples(game);
        self.used_keys = UsedKeys::default();
        self.check_mods();
        if let Some(folder) = self.config.game_folder(game) {
            self.used_keys = UsedKeys::load(folder);
            match RuleFile::load(folder) {
                Ok(rules) => {
                    // Settings that nodes got since then are written out, or a friend with the same rules would not match.
                    if !rules.rules.is_empty() && rules.for_game() != rules {
                        self.save_at = Some(0.0);
                    }
                    self.rules = rules;
                }
                Err(error) => self.broken = Some(error),
            }
            let ctx = ctx.clone();
            self.link = Some(Link::new(mod_folder(folder), move || ctx.request_repaint()));
        }
        self.select(self.rules.rules.first().map(|r| r.id.clone()));
    }

    /// See whether the mod is there, and update old ones in both games.
    fn check_mods(&mut self) {
        let mut updated = Vec::new();
        for game in [Game::Sas1, Game::Sas2] {
            let Some(folder) = self.config.game_folder(game) else {
                continue;
            };
            if mods::state(folder, game) != ModState::Old {
                continue;
            }
            match mods::install(folder, game) {
                Ok(()) => updated.push(game.label()),
                Err(error) => self.message = Some(error),
            }
        }
        if !updated.is_empty() {
            self.note = Some(format!("Updated the mod for {} to version {}. If the game is running, restart it.", updated.join(" and "), mods::VERSION));
        }
        self.installed = self.config.game_folder(self.game).map(|folder| mods::state(folder, self.game)).unwrap_or_default();
    }

    fn install_mod(&mut self) {
        let Some(folder) = self.config.game_folder(self.game) else {
            return;
        };
        match mods::install(folder, self.game) {
            Ok(()) => {
                self.note = Some(format!("Installed the mod for {}, version {}. If the game is running, restart it.", self.game.label(), mods::VERSION));
                self.installed = ModState::Ready;
            }
            Err(error) => self.message = Some(error),
        }
    }

    fn save_config(&mut self) {
        if let Err(error) = self.config.save() {
            self.message = Some(error);
        }
    }

    fn select(&mut self, id: Option<String>) {
        self.selected = id;
        self.editor = NodeEditorState::default();
    }

    /// Save soon. Edits come in one letter at a time.
    fn changed(&mut self, ctx: &egui::Context) {
        self.save_at = Some(ctx.input(|i| i.time) + SAVE_DELAY);
        ctx.request_repaint_after_secs(SAVE_DELAY as f32);
    }

    fn save_now(&mut self) {
        if self.save_at.take().is_none() || self.broken.is_some() {
            return;
        }
        if let Some(folder) = self.config.game_folder(self.game)
            && let Err(error) = self.rules.save(folder)
        {
            self.message = Some(error);
        }
        self.send_rules();
    }

    /// Rules with mistakes are sent as switched off, so half finished edits never run.
    fn send_rules(&mut self) {
        let mut file = self.rules.for_game();
        for rule in &mut file.rules {
            rule.enabled &= validate_graph_script(&rule.script).is_empty();
        }
        if let Some(link) = &mut self.link {
            link.send(&json!({ "type": "rules", "rules": file.rules }));
        }
    }

    fn read_link(&mut self, now: f64) {
        while let Some(event) = self.link.as_mut().and_then(Link::poll) {
            match event {
                LinkEvent::Connected(_) => self.send_rules(),
                LinkEvent::Disconnected => {
                    self.state = GameState::default();
                    self.live.clear();
                }
                LinkEvent::Message(message) => self.on_message(&message, now),
            }
        }
    }

    fn on_message(&mut self, message: &Value, now: f64) {
        let text = |value: &Value| value.as_str().unwrap_or_default().to_string();
        let rows = |key: &str| message[key].as_array().cloned().unwrap_or_default();
        match message["type"].as_str() {
            Some("state") => {
                self.state = GameState {
                    in_world: message["in_world"].as_bool().unwrap_or_default(),
                    on: message["on"].as_bool().unwrap_or_default(),
                    paused: text(&message["paused"]),
                    host_runs: message["host_runs"].as_bool().unwrap_or_default(),
                    version: text(&message["version"]),
                    stopped: message["stopped"]
                        .as_object()
                        .map(|m| m.iter().map(|(id, reason)| (id.clone(), text(reason))).collect())
                        .unwrap_or_default(),
                };
            }
            Some("live") => {
                for row in rows("ran") {
                    let marks = self.live.entry(text(&row[0])).or_default();
                    let error = marks.get(&text(&row[1])).and_then(|m| m.error.clone());
                    marks.insert(text(&row[1]), LiveMark { time: now, error });
                }
                for row in rows("errors") {
                    let mark = LiveMark { time: now, error: Some(text(&row[2])) };
                    self.live.entry(text(&row[0])).or_default().insert(text(&row[1]), mark);
                }
            }
            Some("choices") => {
                let kind = text(&message["of"]);
                let choices: Vec<_> = rows("choices")
                    .iter()
                    .map(|row| {
                        let value = text(&row[0]);
                        Choice {
                            // Effects are numbers, everything else is a name.
                            value: if kind == "buff" { value } else { catalog::text_literal(&value) },
                            label: text(&row[1]),
                        }
                    })
                    .collect();
                if kind == "monster" {
                    catalog::set_who(&choices);
                }
                if kind == "item" {
                    catalog::set_any_item(&choices);
                }
                set_choices(&kind, choices);
            }
            Some("keys") => self.used_keys = serde_json::from_value(message.clone()).unwrap_or_default(),
            Some("log") => {
                self.log.push_back(text(&message["text"]));
                if self.log.len() > MAX_LOG {
                    self.log.pop_front();
                }
            }
            _ => {}
        }
    }

    fn top_bar(&mut self, ui: &mut egui::Ui) {
        let fits = ui.horizontal(|ui| {
            for game in [Game::Sas1, Game::Sas2] {
                if ui.selectable_label(self.game == game, game.label()).clicked() && self.game != game {
                    self.open_game(game, ui.ctx());
                }
            }
            ui.separator();
            let connected = self.link.as_ref().is_some_and(Link::connected);
            let running = mods::numbers(&self.state.version);
            let mine = mods::numbers(mods::VERSION);
            let (color, status) = if !connected && self.installed == ModState::NoBepInEx {
                (ui.visuals().warn_fg_color, "This game needs BepInEx first".to_string())
            } else if !connected && self.installed == ModState::Missing {
                (ui.visuals().warn_fg_color, "The mod is not installed".to_string())
            } else if !connected && self.installed == ModState::Old {
                (ui.visuals().warn_fg_color, "The mod is old".to_string())
            } else if self.installed == ModState::Newer || connected && running > mine {
                (ui.visuals().warn_fg_color, "The mod is newer than this app. Update Rulix".to_string())
            } else if connected && !running.is_empty() && running < mine {
                (ui.visuals().warn_fg_color, "Restart the game to use the updated mod".to_string())
            } else if !connected {
                (ui.visuals().weak_text_color(), "Game not running".to_string())
            } else if !self.state.on {
                (ui.visuals().warn_fg_color, "Rules are switched off".to_string())
            } else if self.state.host_runs {
                (Color32::from_rgb(90, 190, 90), "Live, the host's game runs the rules".to_string())
            } else if !self.state.paused.is_empty() {
                (ui.visuals().warn_fg_color, self.state.paused.clone())
            } else if self.state.in_world {
                (Color32::from_rgb(90, 190, 90), "Live".to_string())
            } else {
                (Color32::from_rgb(90, 190, 90), "Connected, waiting for you to enter the world".to_string())
            };
            ui.label(RichText::new(status).color(color));
            if !connected {
                match self.installed {
                    ModState::NoBepInEx => {
                        let page = mods::bepinex_page(self.game);
                        if ui.button("Get BepInEx").on_hover_text(format!("Opens {page}")).clicked() {
                            ui.ctx().open_url(egui::OpenUrl::new_tab(page));
                        }
                    }
                    ModState::Missing if ui.button("Install mod").clicked() => self.install_mod(),
                    ModState::Old if ui.button("Update mod").clicked() => self.install_mod(),
                    _ => {}
                }
            }
            if connected && ui.button(if self.state.on { "Switch rules off" } else { "Switch rules on" }).clicked() {
                let on = !self.state.on;
                if let Some(link) = &mut self.link {
                    link.send(&json!({ "type": "switch", "on": on }));
                }
            }
            let fits = ui.available_width() >= RIGHT_WIDTH;
            if fits {
                self.right_buttons(ui);
            }
            fits
        });
        if !fits.inner {
            ui.horizontal(|ui| self.right_buttons(ui));
        }
    }

    fn right_buttons(&mut self, ui: &mut egui::Ui) {
        ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
            if ui.button("Theme").clicked() {
                self.theme_open = true;
            }
            if ui.button("Game folder...").clicked() {
                self.choose_folder(ui.ctx());
            }
            self.updates.buttons(ui);
            if UPDATES {
                ui.menu_button("Updates", |ui| {
                    if Updates::checkboxes(ui, &mut self.config.check_updates, &mut self.config.install_updates) {
                        self.save_config();
                    }
                });
            }
        });
    }

    fn choose_folder(&mut self, ctx: &egui::Context) {
        let Some(folder) = rfd::FileDialog::new().set_title("Choose a game folder").pick_folder() else {
            return;
        };
        match steam::find_game_in(&folder) {
            Some((game, folder)) => {
                self.save_now();
                self.config.set_game_folder(game, folder);
                self.open_game(game, ctx);
            }
            None => self.message = Some("This folder does not contain one of the games".to_string()),
        }
    }

    fn rule_list(&mut self, ui: &mut egui::Ui) {
        let mut added = None;
        let mut copy: Option<Vec<Rule>> = None;
        ui.horizontal(|ui| {
            ui.heading("Rules");
            if ui.button("New").clicked() {
                let id = self.rules.add("New rule", starter_script());
                self.select(Some(id));
                self.changed(ui.ctx());
            }
            ui.menu_button("Examples", |ui| {
                for group in self.examples.chunk_by(|a, b| a.group == b.group) {
                    ui.menu_button(&group[0].group, |ui| {
                        for example in group {
                            if ui.button(&example.name).on_hover_text(&example.doc).clicked() {
                                added = Some(example.clone());
                            }
                        }
                    });
                }
            });
            ui.menu_button("Share", |ui| {
                let on = self.rules.rules.iter().filter(|r| r.enabled).count();
                let one = self.rules.rules.iter().find(|r| Some(&r.id) == self.selected.as_ref());
                if ui.add_enabled(one.is_some(), egui::Button::new("Copy this rule")).clicked() {
                    copy = one.map(|rule| vec![rule.clone()]);
                }
                if ui
                    .add_enabled(on > 0, egui::Button::new(format!("Copy all rules that are on ({on})")))
                    .on_hover_text("For playing online, where everyone needs the same rules")
                    .clicked()
                {
                    copy = Some(self.rules.rules.iter().filter(|r| r.enabled).cloned().collect());
                }
                if ui.button("Paste a code...").clicked() {
                    self.pasted = Some(String::new());
                }
            });
        });
        if let Some(rules) = copy {
            self.copy_code(ui.ctx(), &rules);
        }
        if let Some(example) = added {
            let id = self.rules.add(&example.name, example.script);
            self.select(Some(id));
            self.changed(ui.ctx());
        }
        for line in self.used_keys.switch_conflicts(mods::mod_name(self.game)) {
            ui.colored_label(ui.visuals().warn_fg_color, format!("Switching all rules: {line}"))
                .on_hover_text(format!("To use another key, change SwitchKey in BepInEx/config/amione.{}.cfg", mods::mod_name(self.game)));
        }
        let rules = &self.rules.rules;
        let conflicts: Vec<_> = rules.iter().map(|r| if r.enabled { self.used_keys.conflicts(r, rules) } else { Vec::new() }).collect();
        let mut changed = false;
        let mut select = None;
        egui::ScrollArea::vertical().auto_shrink([false, true]).show(ui, |ui| {
            for (rule, conflicts) in self.rules.rules.iter_mut().zip(&conflicts) {
                ui.horizontal(|ui| {
                    changed |= ui.checkbox(&mut rule.enabled, "").on_hover_text("Run this rule").changed();
                    let selected = self.selected.as_ref() == Some(&rule.id);
                    let problem = problem(rule, &self.state);
                    let mut name = RichText::new(&rule.name);
                    if problem.is_some() {
                        name = name.color(ui.visuals().error_fg_color);
                    } else if !conflicts.is_empty() {
                        name = name.color(ui.visuals().warn_fg_color);
                    }
                    let mut label = ui.selectable_label(selected, name);
                    let notes: Vec<_> = problem.into_iter().chain(conflicts.iter().cloned()).collect();
                    if !notes.is_empty() {
                        label = label.on_hover_text(notes.join("\n"));
                    }
                    if label.clicked() && !selected {
                        select = Some(rule.id.clone());
                    }
                });
            }
        });
        if changed {
            self.changed(ui.ctx());
        }
        if select.is_some() {
            self.select(select);
        }
        ui.separator();
        self.rule_details(ui);
    }

    fn copy_code(&mut self, ctx: &egui::Context, rules: &[Rule]) {
        match share::encode(self.game, rules.iter()) {
            Ok(code) => {
                let what = match rules {
                    [rule] => format!("the rule {}", rule.name),
                    _ => format!("{} rules", rules.len()),
                };
                self.note = Some(format!("Copied a code for {what}. Your friend can use it with Share, Paste a code."));
                ctx.copy_text(code);
                // A file from an older version can miss new defaults. Saving it again keeps both players the same.
                self.changed(ctx);
            }
            Err(error) => self.message = Some(error),
        }
    }

    /// The window where a code from a friend goes. It shows what is inside before anything changes.
    fn paste_window(&mut self, ctx: &egui::Context) {
        let Some(mut text) = self.pasted.take() else {
            return;
        };
        let mut open = true;
        let mut done = None;
        let mut switch_to = None;
        let place = ctx.content_rect().center_top() + egui::vec2(-230.0, 120.0);
        let window = egui::Window::new("Paste a code").open(&mut open).collapsible(false).resizable(false);
        window.default_width(460.0).default_pos(place).show(ctx, |ui| {
            ui.label("Paste the code from your friend here.");
            egui::ScrollArea::vertical().id_salt("code").max_height(90.0).show(ui, |ui| {
                let edit = ui.add(egui::TextEdit::multiline(&mut text).desired_rows(4).desired_width(f32::INFINITY).font(egui::TextStyle::Monospace));
                if text.is_empty() {
                    edit.request_focus();
                }
            });
            if text.trim().is_empty() {
                return;
            }
            let shared = match share::decode(&text) {
                Ok(shared) => shared,
                Err(error) => {
                    ui.colored_label(ui.visuals().error_fg_color, error);
                    return;
                }
            };
            ui.separator();
            if shared.game != self.game {
                ui.label(format!("These rules are for {}.", shared.game.label()));
                if ui.button(format!("Open {}", shared.game.label())).clicked() {
                    switch_to = Some(shared.game);
                }
                return;
            }
            egui::ScrollArea::vertical().id_salt("shared").max_height(220.0).auto_shrink([false, true]).show(ui, |ui| {
                for rule in &shared.rules {
                    let have = self.rules.rules.iter().any(|r| share::same(&r.script, &rule.script));
                    let errors = validate_graph_script(&rule.script);
                    if let Some(error) = errors.first() {
                        ui.colored_label(ui.visuals().error_fg_color, format!("{} (will not run: {})", rule.name, error.message));
                    } else {
                        ui.label(if have { format!("{} (you have this)", rule.name) } else { rule.name.clone() });
                    }
                }
            });
            ui.separator();
            ui.horizontal(|ui| {
                if ui.button("Add to my rules").clicked() {
                    done = Some((shared.rules.clone(), false));
                }
                if ui.button("Use only these").on_hover_text("For playing online. Your other rules stay in the list, switched off.").clicked() {
                    done = Some((shared.rules.clone(), true));
                }
            });
        });
        if let Some((rules, only)) = done {
            let first = self.rules.add_shared(&rules, only);
            self.select(first);
            self.changed(ctx);
            return;
        }
        if let Some(game) = switch_to {
            self.open_game(game, ctx);
        }
        if open {
            self.pasted = Some(text);
        }
    }

    fn rule_details(&mut self, ui: &mut egui::Ui) {
        let Some(index) = self.rules.rules.iter().position(|r| Some(&r.id) == self.selected.as_ref()) else {
            return;
        };
        let rule = &mut self.rules.rules[index];
        if ui.text_edit_singleline(&mut rule.name).changed() {
            rule.script.name = rule.name.clone();
            self.changed(ui.ctx());
        }
        for line in self.used_keys.conflicts(&self.rules.rules[index], &self.rules.rules) {
            ui.colored_label(ui.visuals().warn_fg_color, line);
        }
        ui.horizontal(|ui| {
            let can_test = self.state.in_world && self.state.on;
            if ui
                .add_enabled(can_test, egui::Button::new("Test"))
                .on_hover_text("Run this rule now in the game, as if it was started")
                .on_disabled_hover_text("Enter the world in the game first")
                .clicked()
            {
                self.save_now();
                self.test(index);
            }
            if ui.button("Copy").on_hover_text("Make a second rule like this one").clicked() {
                let rule = self.rules.rules[index].clone();
                let id = self.rules.add(&format!("{} copy", rule.name), rule.script);
                self.select(Some(id));
                self.changed(ui.ctx());
            }
            let id = self.rules.rules[index].id.clone();
            let sure = self.confirm_delete.as_ref() == Some(&id);
            if ui.button(if sure { "Really delete?" } else { "Delete" }).clicked() {
                if sure {
                    self.confirm_delete = None;
                    self.rules.rules.remove(index);
                    let next = self.rules.rules.get(index).or(self.rules.rules.last()).map(|r| r.id.clone());
                    self.select(next);
                    self.changed(ui.ctx());
                } else {
                    self.confirm_delete = Some(id);
                }
            }
        });
    }

    fn test(&mut self, index: usize) {
        let rule = &self.rules.rules[index];
        let starters: Vec<_> = rule.script.graph.nodes.iter().filter(|(_, n)| n.kind.is_event()).map(|(id, _)| id.clone()).collect();
        // With a starter selected in the editor only that one runs.
        let picked: Vec<_> = starters.iter().filter(|id| self.editor.selected_nodes.contains(*id)).cloned().collect();
        let id = rule.id.clone();
        for node in if picked.is_empty() { starters } else { picked } {
            if let Some(link) = &mut self.link {
                link.send(&json!({ "type": "test", "rule": id, "node": node }));
            }
        }
    }

    fn show_editor(&mut self, ui: &mut egui::Ui) {
        let theme = editor_visuals(ui.style(), None);
        let Some(rule) = self.rules.rules.iter_mut().find(|r| Some(&r.id) == self.selected.as_ref()) else {
            ui.centered_and_justified(|ui| ui.label("Make a new rule to start"));
            return;
        };
        open_script(&mut self.editor, &rule.id, &rule.script);
        // Nodes inside functions are reported with the function in front.
        let prefix = match (self.editor.mode, &self.editor.selected_function) {
            (EditorMode::Functions, Some(function)) => format!("{function}/"),
            _ => String::new(),
        };
        self.editor.live = self
            .live
            .get(&rule.id)
            .into_iter()
            .flatten()
            .filter_map(|(path, mark)| {
                let node = path.strip_prefix(&prefix)?;
                (!node.contains('/')).then(|| (node.to_string(), mark.clone()))
            })
            .collect();
        let outcome = edit_script(ui, &mut rule.script, &mut self.editor, &rule.name, &theme);
        if outcome.changed {
            // Old errors may be fixed now. The game reports them again if not.
            self.live.remove(&rule.id);
            self.changed(ui.ctx());
        }
        if outcome.close {
            self.select(None);
        }
    }

    fn bottom(&mut self, ui: &mut egui::Ui) {
        if let Some(message) = self.message.clone() {
            ui.horizontal(|ui| {
                ui.colored_label(ui.visuals().error_fg_color, message);
                if ui.small_button("Close").clicked() {
                    self.message = None;
                }
            });
        }
        if let Some(note) = self.note.clone() {
            ui.horizontal(|ui| {
                ui.label(note);
                if ui.small_button("Close").clicked() {
                    self.note = None;
                }
            });
        }
        egui::CollapsingHeader::new(format!("Log ({})", self.log.len())).id_salt("log").show(ui, |ui| {
            if ui.small_button("Clear").clicked() {
                self.log.clear();
            }
            egui::ScrollArea::vertical().max_height(160.0).stick_to_bottom(true).auto_shrink([false, true]).show(ui, |ui| {
                for line in &self.log {
                    ui.monospace(line);
                }
            });
        });
    }
}

/// Why a rule does not run, or nothing when it is fine.
fn problem(rule: &Rule, state: &GameState) -> Option<String> {
    if let Some(reason) = state.stopped.get(&rule.id) {
        return Some(format!("Stopped: {reason}. Change the rule or switch it off and on to try again."));
    }
    let errors = validate_graph_script(&rule.script);
    let first = errors.first()?;
    Some(format!("This rule has mistakes and does not run: {}", first.message))
}

impl eframe::App for RulixApp {
    fn ui(&mut self, ui: &mut egui::Ui, _frame: &mut eframe::Frame) {
        let now = ui.input(|i| i.time);
        self.read_link(now);
        if matches!(self.installed, ModState::NoBepInEx | ModState::Missing) && now >= self.next_mod_check {
            self.next_mod_check = now + MOD_CHECK;
            self.check_mods();
        }
        if let Some(at) = self.save_at {
            if at <= now {
                self.save_now();
            } else {
                // The window can wake up a little early, and then nothing else would wake it again.
                ui.ctx().request_repaint_after_secs((at - now) as f32);
            }
        }
        egui::Panel::top("top").show(ui, |ui| self.top_bar(ui));
        egui::Panel::bottom("bottom").show(ui, |ui| self.bottom(ui));
        let settings = UpdateSettings {
            check: &mut self.config.check_updates,
            install: &mut self.config.install_updates,
            last_version: &mut self.config.last_version,
        };
        if self.updates.show(ui.ctx(), settings, false) {
            self.save_config();
        }
        if let Some(error) = self.broken.clone() {
            egui::CentralPanel::default().show(ui, |ui| {
                ui.colored_label(ui.visuals().error_fg_color, error);
                ui.label("Fix or remove the file and choose the game again. Rulix does not touch it.");
            });
            return;
        }
        if self.config.game_folder(self.game).is_none() {
            egui::CentralPanel::default().show(ui, |ui| {
                ui.centered_and_justified(|ui| ui.label(format!("{} was not found. Choose its folder at the top right.", self.game.label())))
            });
            return;
        }
        egui::Panel::left("rules").default_size(240.0).show(ui, |ui| self.rule_list(ui));
        egui::CentralPanel::default().show(ui, |ui| self.show_editor(ui));
        self.paste_window(ui.ctx());
        let response = show_theme_window(ui.ctx(), &mut self.theme_open, &mut self.theme, &mut self.theme_editor);
        if response.reset_default {
            self.config.theme = None;
            Theme::reset_context(ui.ctx());
            self.save_config();
        } else if response.changed {
            self.config.theme = Some(self.theme.clone());
            self.theme.apply(ui.ctx());
            self.save_config();
        }
    }

    fn on_exit(&mut self, _gl: Option<&eframe::glow::Context>) {
        self.save_now();
    }
}

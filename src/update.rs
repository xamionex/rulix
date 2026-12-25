//! What the shared changelog popup and update check need to know about this app.

use sas_ui::AppInfo;

pub const APP: AppInfo = AppInfo {
    name: "Rulix",
    repo: "xamionex/rulix",
    version: env!("CARGO_PKG_VERSION"),
    changelog: include_str!("../CHANGELOG.md"),
    setting_hint: None,
};

#[cfg(test)]
mod tests {
    #[test]
    fn changelog_has_this_version() {
        assert_eq!(sas_ui::changelog_problem(&super::APP), None, "add the changes to CHANGELOG.md");
    }
}

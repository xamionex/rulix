using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using Rulix;

// Runs the engine without a game. Usage: dotnet run --project mods/tests
// The rules come from tests/fixtures.json, which the tests of the app validate too, so both sides agree on the format.

// With two rule files it only says whether two players with these files would match: dotnet run --project mods/tests a.json b.json
if (args.Length == 2)
{
    var prints = args.Select(file =>
    {
        var engine = new Engine(NodeList.Embedded("sas1"), new Host());
        engine.Load(File.ReadAllText(file));
        return engine.Fingerprint;
    }).ToArray();
    Console.WriteLine(prints[0] == prints[1] ? "The same rules." : "Different rules.");
    return prints[0] == prints[1] ? 0 : 1;
}

var failures = 0;
var fixturePath = Path.Combine(AppContext.BaseDirectory, "../../../../../tests/fixtures.json");
var fixtures = MiniJson.AsObject(MiniJson.Parse(File.ReadAllText(fixturePath)));

void Check(bool ok, string what)
{
    if (ok) return;
    failures++;
    Console.WriteLine("FAILED: " + what);
}

void Equal(string expected, string actual, string what) { Check(expected == actual, what + "\n  expected: " + expected + "\n  actual:   " + actual); }

string Rules(params string[] names)
{
    return JsonWriter.Write(JsonWriter.Obj("rules", names.Select(n => JsonWriter.Obj("id", n, "name", n, "enabled", true, "script", fixtures[n])).ToArray()));
}

(Engine, Host) Load(params string[] names)
{
    var host = new Host();
    var engine = new Engine(NodeList.Embedded("sas1"), host) { Random = new Random(1) };
    engine.Handle("log", (a, e) => { host.Lines.Add(a[0].AsString()); return null; });
    engine.Handle("kill", (a, e) => { host.Lines.Add("kill " + a[0].Display()); engine.Fire("on_death", "target", a[0], "killer", -1.0, "x", 0.0, "y", 0.0); return null; });
    engine.Load(Rules(names));
    return (engine, host);
}

void Frames(Engine engine, int count) { for (int i = 0; i < count; i++) engine.Update(0.1); }

{
    var (engine, host) = Load("wait");
    engine.Fire("on_kill", "target", 7.0, "x", 1.0, "y", 2.0);
    Equal("before 7", host.Text, "runs up to the wait right away");
    Frames(engine, 9);
    Equal("before 7", host.Text, "still waiting");
    Frames(engine, 2);
    Equal("before 7|after 7", host.Text, "goes on after the wait and still knows the event");
}
{
    var (engine, host) = Load("loops");
    engine.Fire("on_kill", "target", 1.0, "x", 0.0, "y", 0.0);
    Equal("0|1|a|c|5|done", host.Text, "repeat, break, for each, continue, function value and the end");
}
{
    var (engine, host) = Load("wait_in_function");
    engine.Fire("on_kill", "target", 1.0, "x", 0.0, "y", 0.0);
    Frames(engine, 20);
    Equal("in|out|end", host.Text, "a called function can wait and the caller goes on after it");
}
{
    var (engine, host) = Load("wait_in_value");
    engine.Fire("on_kill", "target", 1.0, "x", 0.0, "y", 0.0);
    Check(host.Logged.Any(l => l.Contains("can't Wait")), "a wait inside a value is reported");
}
{
    var (engine, host) = Load("endless");
    engine.Fire("on_kill", "target", 1.0, "x", 0.0, "y", 0.0);
    Check(engine.Rules[0].StoppedBecause != null, "an endless loop is stopped");
    var count = host.Logged.Count;
    engine.Fire("on_kill", "target", 1.0, "x", 0.0, "y", 0.0);
    Check(host.Logged.Count == count, "a stopped rule does not start again");
}
{
    var (engine, host) = Load("self_trigger");
    engine.Fire("on_death", "target", 1.0, "killer", -1.0, "x", 0.0, "y", 0.0);
    Check(engine.Rules[0].StoppedBecause != null, "a rule that triggers itself is stopped");
    Check(host.Lines.Count <= Engine.MaxNesting, "and it stops early");
}
{
    var (engine, host) = Load("every", "variables");
    Frames(engine, 26);
    Equal("tick 1|tick 2", host.Text, "every second, counted in a shared variable");
    engine.Load(Rules("every", "wait"));
    Frames(engine, 6);
    Equal("tick 1|tick 2|tick 3", host.Text, "an unchanged rule keeps its timer when other rules change");
}
{
    var (engine, host) = Load("wait");
    engine.Fire("on_kill", "target", 7.0, "x", 1.0, "y", 2.0);
    engine.Load(Rules());
    Frames(engine, 20);
    Equal("before 7", host.Text, "removing a rule stops its runs");
}
{
    var (engine, host) = Load("variables");
    engine.Fire("signal", "name", "count", "value", 1.0);
    engine.Fire("signal", "name", "other", "value", 1.0);
    Equal("tick 1", host.Text, "signals are matched by name");
}
{
    var (engine, host) = Load("wait");
    engine.Test("wait", engine.Rules[0].Events[0].Id);
    Equal("before 0", host.Text, "the test button starts one event");
    engine.TakeReport();
    Check(engine.TakeReport() == null, "a report is only sent once");
}
{
    var (engine, host) = Load("started");
    Frames(engine, 3);
    Equal("started", host.Text, "On Start runs once");
    engine.Load(Rules("started", "wait"));
    Frames(engine, 3);
    Equal("started", host.Text, "and not again when another rule changes");
    engine.NewSession();
    Frames(engine, 3);
    Equal("started|started", host.Text, "but again in a new session");
}
{
    var (engine, host) = Load("wait_in_value");
    for (int i = 0; i < 5; i++) engine.Fire("on_kill", "target", 1.0, "x", 0.0, "y", 0.0);
    Check(host.Logged.Count == 1, "a repeated error is logged once");
}
{
    var (engine, host) = Load("optional_setting");
    engine.Handle("nearest_enemy", (a, e) => a.Length);
    engine.Fire("on_kill", "target", 1.0, "x", 0.0, "y", 0.0);
    Equal("2|3", host.Text, "a text works with and without a setting that is newer than it");
}
{
    var host = new FakeSession { IsHost = true };
    var guest = new FakeSession { Peer = host };
    host.Peer = guest;
    var a = new Online(host, "1");
    var b = new Online(guest, "1");
    double now = 0;
    void Run(double seconds, string rulesA, string rulesB, bool onB = true)
    {
        for (double end = now + seconds; now < end; now += 0.2)
        {
            a.Update(now, rulesA, true, true);
            b.Update(now, rulesB, true, onB);
        }
    }
    Run(1, "x", "x");
    Check(a.PauseReason == null && host.RulesActive, "alone the rules run");
    host.Active = guest.Active = true;
    a.Update(now, "x", true, true);
    Check(a.PauseReason != null, "off until the other player answered");
    Run(3, "x", "x");
    Check(a.PauseReason == null && !a.HostRuns, "same rules, the host runs them");
    Check(b.PauseReason != null && b.HostRuns, "and the guest does not");
    Run(1, "x", "y");
    Check(a.PauseReason == "Rules are off: Friend has different rules" && b.PauseReason == a.PauseReason, "different rules are off on both sides");
    Run(1, "x", "x", false);
    Check(a.PauseReason == "Rules are off: Friend switched them off", "the other player can switch them off");
    host.Get(new byte[] { 1, 2, 3 });
    host.Get(System.Text.Encoding.UTF8.GetBytes("[[["));
    host.Get(System.Text.Encoding.UTF8.GetBytes("[1]"));
    host.Get(System.Text.Encoding.UTF8.GetBytes("{\"version\":1,\"rules\":[],\"on\":\"x\"}"));
    Run(3, "x", "x");
    Check(a.PauseReason == null, "broken messages change nothing for long");
    guest.Peer = null;
    Run(60, "x", "x");
    Check(a.PauseReason == null, "a friend in a loading screen or another window still has the same rules");
    guest.Peer = host;
    Run(1, "x", "y");
    Check(a.PauseReason == "Rules are off: Friend has different rules", "and a change is noticed right after that");
    host.Blocked = "no";
    Run(1, "x", "x");
    Equal("no", a.PauseReason, "the session can forbid rules");
    host.Active = false;
    Run(1, "x", "x");
    Check(a.PauseReason == null, "on again after the session");
}
{
    var silent = new FakeSession { IsHost = true, Active = true };
    var online = new Online(silent, "1");
    double now = 0;
    void Run(double seconds) { for (double end = now + seconds; now < end; now += 0.2) online.Update(now, "x", true, true); }
    Run(5);
    now += 100;
    Run(5);
    Check(online.Checking && online.PauseReason == "Rules are off: checking the rules of Friend", "our own loading screen doesn't count as silence");
    Run(10);
    Check(!online.Checking && online.PauseReason == "Rules are off: no answer from Friend. Do they have Rulix?", "someone who never answers is reported");
}
{
    var notice = new StatusNotice();
    Check(notice.Update(0, StatusNotice.On, false) == null, "nothing to say when the rules are on from the start");
    Equal("checking", notice.Update(1, "checking", true), "checking is shown right away");
    Check(notice.Update(1.2, StatusNotice.On, false) == null, "the result has to last a moment");
    Equal(StatusNotice.On, notice.Update(2.3, StatusNotice.On, false), "then it says that the rules are on");
    Check(notice.Update(9, StatusNotice.On, false) == null, "but only once");
    Check(notice.Update(10, "off", false) == null && notice.Update(10.5, StatusNotice.On, false) == null && notice.Update(20, StatusNotice.On, false) == null, "a short interruption is not shown");
    Check(notice.Update(30, "off", false) == null, "a longer one");
    Equal("off", notice.Update(31.1, "off", false), "is");
}
{
    var one = Rule.Parse(MiniJson.Parse("{\"id\":\"a\",\"script\":{\"graph\":{\"nodes\":{\"n1\":{\"kind\":\"event\",\"function\":\"tick\",\"pos\":[1,2]}}}}}"));
    var two = Rule.Parse(MiniJson.Parse("{\"id\":\"b\",\"name\":\"x\",\"script\":{\"graph\":{\"next_id\":5,\"nodes\":{\"n1\":{\"function\":\"tick\",\"pos\":[9,9],\"kind\":\"event\"}}}}}"));
    Equal(one.Canonical, two.Canonical, "positions, names and key order do not change what a rule does");
}
{
    var (engine, host) = Load("change_damage");
    var hit = engine.Fire("before_damage", "target", 1.0, "attacker", -1.0, "amount", 5.0, "x", 0.0, "y", 0.0);
    Check(hit.Values["amount"].AsNumber() == 11.0 && !hit.Cancelled, "rules change the damage, and see their own change");
    Equal("11", host.Text, "the variable follows the change");
}
{
    var (engine, host) = Load("cancel", "cancel_late", "cancel_wrong");
    var death = engine.Fire("before_death", "target", 1.0, "killer", -1.0, "x", 0.0, "y", 0.0);
    Check(death.Cancelled, "a rule can cancel an event");
    Check(!engine.Fire("on_kill", "target", 1.0, "x", 0.0, "y", 0.0).Cancelled, "but only one that has not happened yet");
    Check(host.Logged.Any(l => l.Contains("starts with a Before node")), "and it says so");
    Frames(engine, 3);
    Check(host.Logged.Any(l => l.Contains("too late")), "after a wait it is too late");
}
{
    var down = new string[0];
    var buttons = new KeyTracker(name => name != "typo" ? down.Contains(name) : throw new RuleException("there is no button called 'typo'"));
    // One frame with these buttons held. The answer is what started in it.
    string Frame(string held, params string[] combos)
    {
        down = held.Split(',');
        buttons.Update();
        return string.Join("|", combos.Where(c => buttons.Pressed(c)).ToArray());
    }
    string Hold(string[] combos, params string[] frames) { return string.Join(",", frames.Select(f => Frame(f, combos)).ToArray()); }

    Equal(",,R3,,", Hold(new[] { "R3" }, "R3", "", "R3", "R3", ""), "a button starts once when it goes down, but not when it was held before");
    var sticks = new[] { "L3", "R3", "L3+R3" };
    Equal(",,L3,,,R3", Hold(sticks, "", "L3", "", "", "R3", ""), "a button that is part of a combo starts when it is let go");
    Equal(",,L3+R3,,", Hold(sticks, "", "L3", "L3,R3", "R3", ""), "but not when it became the combo");
    Equal(",L3+R3,", Hold(sticks, "", "R3,L3", ""), "also when both go down in the same frame");
    Equal(",,L3+R3,,L3+R3,,", Hold(sticks, "", "L3", "L3,R3", "L3", "L3,R3", "", ""), "the combo starts again when one of its buttons is pressed again");
    buttons.SetOthers(new[] { "Shift+T", "", "M" });
    Equal(",,,,T", Hold(new[] { "T" }, "", "Shift,T", "", "T", ""), "a combo of another mod counts too");
    Equal(",M", Hold(new[] { "M" }, "", "M"), "the same key in another mod changes nothing");
    Equal(",,,LeftShift", Hold(new[] { "LeftShift" }, "", "LeftShift,Shift", "LeftShift,Shift", ""), "Shift+T has the left Shift key in it");
    Equal(",,", Hold(new[] { "LeftShift" }, "", "LeftShift,Shift", "LeftShift,Shift,T"), "so pressing it is not a press of that key");
    Equal(",,D1", Hold(new[] { "D1", "Shift+1" }, "", "D1,1", ""), "the number keys have two names");
    Equal(",", Hold(new[] { "none", "", " + " }, "", "none"), "nothing never starts");
    buttons.Reset();
    Equal(",", Hold(new[] { "R3" }, "R3", "R3"), "after a break held buttons are not a press");
    try
    {
        Frame("", "R3+typo");
        Check(false, "a name that does not exist is a mistake");
    }
    catch (RuleException) { }
}
{
    var names = new[] { "LeftShift", "LeftControl", "T", "F3", "F4", "F9", "M", "Left" };
    string Keys(string value, bool aboutKeys)
    {
        var use = KeySetting.Parse(value, aboutKeys, names.Contains, code => code == -28 ? "L3" : code == -17 ? "Y" : null);
        return use == null ? "no keys" : use.Key + "/" + use.Button;
    }
    Equal("Shift+T/L3+Y", Keys("LeftShift|T|-28|-17|1", false), "a combo for the keyboard and one for the controller");
    Equal("F9/", Keys("None|F9|0|0", false), "the last part can be missing");
    Equal("/", Keys("None|F3|-28|-17|0", true), "switched off");
    Equal("F4/", Keys("F4", true), "one key");
    Equal("LeftControl+M/", Keys("LeftControl + M", true), "two keys");
    Equal("no keys", Keys("Left", false), "a word that only happens to be a key");
    Equal("no keys", Keys("Shared", true), "a word that is no key");
    Equal("no keys", Keys("p0:0=-2|0", true), "another list with lines");
}
new ExampleTests(Path.Combine(Path.GetDirectoryName(fixturePath), "../examples.json"), Equal).Run();
{
    var file = Path.GetTempFileName();
    var link = new LiveLink(file, Console.WriteLine);
    link.Start();
    var info = MiniJson.AsObject(MiniJson.Parse(File.ReadAllText(file)));
    File.Delete(file);
    TcpClient Connect(string token)
    {
        var client = new TcpClient("127.0.0.1", (int)(double)info["port"]) { ReceiveTimeout = 2000 };
        var hello = System.Text.Encoding.UTF8.GetBytes("{\"token\":\"" + token + "\"}\n{\"type\":\"ping\"}\n");
        client.GetStream().Write(hello);
        return client;
    }
    using (var stranger = Connect("wrong"))
    {
        int read;
        try { read = stranger.GetStream().ReadByte(); }
        catch (IOException) { read = -1; }
        Check(read == -1 && !link.Connected, "a wrong token is turned away");
    }
    using (var app = Connect((string)info["token"]))
    {
        var types = new List<string>();
        for (int i = 0; i < 200 && types.Count < 2; i++)
        {
            var message = link.Receive();
            if (message == null) Thread.Sleep(10);
            else types.Add((string)message["type"]);
        }
        Equal("hello,ping", string.Join(",", types), "messages arrive in order");
        link.Send(JsonWriter.Obj("type", "log", "text", "line\nbreak"));
        Equal("{\"text\":\"line\\nbreak\",\"type\":\"log\"}", new StreamReader(app.GetStream()).ReadLine(), "messages to the app are one line");
    }
}

{
    var root = Path.Combine(Path.GetTempPath(), "rulix-backup-" + Guid.NewGuid());
    var saves = Path.Combine(root, "savedata");
    var old = Path.Combine(root, "game", "backups");
    Directory.CreateDirectory(saves);
    Directory.CreateDirectory(old);
    var save = Path.Combine(saves, "dat1.slv");
    File.WriteAllText(save, "new");
    for (int i = 10; i < 20; i++) File.WriteAllText(Path.Combine(old, "dat1 2020-01-" + i + " 00-00-00.slv"), "old" + i);
    File.WriteAllText(Path.Combine(old, "dat2 2020-01-01 00-00-00.slv"), "other");
    var folder = SaveBackup.FolderFor(save);
    Equal(Path.Combine(root, "Rulix backups"), folder, "copies go next to savedata");
    Equal(Path.Combine(root, "SaltAndSanctuary", "Rulix backups"), SaveBackup.FolderFor(Path.Combine(root, "SaltAndSanctuary", "dat1.slv")), "without savedata they go beside the save");
    var backup = new SaveBackup(old, _ => { });
    backup.Make(save);
    backup.Make(save);
    var copies = Directory.GetFiles(folder, "dat1 *.slv").OrderBy(f => f, StringComparer.Ordinal).ToArray();
    Equal("10", copies.Length.ToString(), "the newest 10 copies stay");
    Equal("old11,new", File.ReadAllText(copies.First()) + "," + File.ReadAllText(copies.Last()), "old copies are moved and the oldest goes first");
    Check(File.Exists(Path.Combine(folder, "dat2 2020-01-01 00-00-00.slv")) && !Directory.Exists(old), "the old folder is emptied and removed");
    Equal("1", Directory.GetFileSystemEntries(saves).Length.ToString(), "savedata only has the save");
    Directory.Delete(root, true);
}

Console.WriteLine(failures == 0 ? "All tests passed." : failures + " test(s) failed.");
return failures == 0 ? 0 : 1;

sealed class Host : IRuleHost
{
    public readonly List<string> Lines = new List<string>();
    public readonly List<string> Logged = new List<string>();
    public string Text => string.Join("|", Lines);
    public bool Matches(string ev, Val[] settings, EventContext context) { return ev != "signal" || settings[0].SameAs(context.Values["name"]); }
    public void Log(string message) { Logged.Add(message); }
}

sealed class FakeSession : ISession
{
    public FakeSession Peer;
    public bool RulesActive;
    public bool Active { get; set; }
    public bool IsHost { get; set; }
    public string Blocked { get; set; }
    public KeyValuePair<string, string>[] Others { get { return new[] { new KeyValuePair<string, string>("1", "Friend") }; } }
    public event Action<string, byte[]> Received;
    public void Send(string to, byte[] data) { Peer?.Get(data); }
    public void Get(byte[] data) { Received?.Invoke("1", data); }
    public void SetRulesActive(bool active) { RulesActive = active; }
}

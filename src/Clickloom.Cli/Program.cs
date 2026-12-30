// Runs one task from the command line. Made for testing.
// Risky steps are refused unless --yes is given.
using System.Text.Json;
using Clickloom.Core;

string? Arg(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }

// clickloom-cli --serve [--bonsai 4B|9B --data folder] [--searx folder]: starts the helper programs as the app does, and keeps them running.
if (args.Contains("--serve"))
{
    using var web = new HttpClient { Timeout = TimeSpan.FromHours(1) };
    var data = Path.GetFullPath(Arg("--data") ?? "data");
    var servers = new List<LocalServer>();
    if (Arg("--searx") is { } dir)
    {
        servers.Add(await Searx.Start(Path.GetFullPath(dir), Path.Combine(data, "search"), web));
        Console.WriteLine("SEARCH " + servers[^1].BaseUrl);
    }
    if (Arg("--bonsai") is { } size)
    {
        var bonsai = new Bonsai(data, web);
        await bonsai.Download(size, new Progress<(string, double)>(), default);
        servers.Add(await bonsai.Start(size));
        Console.WriteLine("MODEL " + servers[^1].BaseUrl + "/v1");
    }
    Console.WriteLine("READY");
    await Task.Delay(Timeout.Infinite);
}

var task = Arg("--task");
var jobFile = Arg("--job");
var saved = args.Contains("--continue") ? JsonSerializer.Deserialize<Job>(File.ReadAllText(jobFile!)) : null;
if (task is null && saved is null && !args.Contains("--chat") && Arg("--record") is null && Arg("--play") is null)
{
    Console.Error.WriteLine("""
        clickloom-cli --task "what to do" --llm http://127.0.0.1:8080/v1 [--model name] [--search http://127.0.0.1:8888] [--browser chrome|firefox] [--yes]
                     [--agents 4|1] [--job file]   Four agents work together unless --agents 1 is given.
        clickloom-cli --continue --job file ...   Goes on with a stopped job.
        clickloom-cli --chat --data folder ...       Keeps running, and takes its tasks from the extension's chat.
        clickloom-cli --task ... --save file         Also saves the steps that worked. --learn --skills folder also saves a skill.
        clickloom-cli --record file | --play file [--times 20] [--secret password]
        For a cloud model: --service Claude|DeepSeek|Gemini, with the key in the CLICKLOOM_KEY variable.
        """);
    return 2;
}
using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) }; // as in the app
var browser = Arg("--browser") ?? "chrome";
var service = Arg("--service");
var model = service is not null
    ? Settings.CloudModel(http, service, Arg("--model") ?? new Settings().ModelNames[service], Environment.GetEnvironmentVariable("CLICKLOOM_KEY") ?? throw new ArgumentException("Set CLICKLOOM_KEY."))
    : new OpenAiFormatModel(http, Arg("--llm") ?? "http://127.0.0.1:8080/v1", Arg("--model") ?? "local", null, JsonMode.Schema);

await using var hub = new BrowserHub(Environment.GetEnvironmentVariable("CLICKLOOM_PIPE"));
hub.Notice += t => Console.WriteLine("   " + t);
hub.Start();
for (var end = DateTime.UtcNow.AddSeconds(60); !hub.Browsers.Contains(browser);)
{
    if (DateTime.UtcNow > end) { Console.Error.WriteLine($"The {browser} extension did not connect."); return 3; }
    await Task.Delay(200);
}
var yes = args.Contains("--yes");
var search = new SearxSearch(http, Arg("--search") ?? "http://127.0.0.1:8888");
var searchPage = Arg("--search-page") ?? new AgentOptions().BrowserSearchUrl;
var user = new AskUser(q => { Console.WriteLine($"   Approval {(yes ? "given" : "refused")}: {q.ReplaceLineEndings(" ")}"); return Task.FromResult(yes); }, q => { Console.WriteLine("   " + q); return Task.FromResult(Arg("--secret")); });
void Say(string who, string text) => Console.WriteLine(who == "" ? "   " + text : $"{who}: {text}");
var teamOptions = new TeamOptions { Agent = new AgentOptions { MaxSteps = 20, BrowserSearchUrl = searchPage } };
if (args.Contains("--chat"))
{
    _ = new ChatSession(hub, Stores.In(Arg("--data")!), (_, _) => Task.FromResult<IModel?>(model), (_, _) => Task.FromResult<ISearch>(search), teamOptions);
    Console.WriteLine("READY");
    await Task.Delay(Timeout.Infinite);
}
if (Arg("--record") is { } recordFile)
{
    // Records what the user does in the browser until a line is typed here.
    var steps = new List<FlowStep>();
    hub.Recorded += s => { lock (steps) steps.Add(Recording.Step(s)); };
    hub.Caused += k => { lock (steps) Recording.Caused(steps, k); };
    await hub.Send(browser, new { name = "record_start" });
    Console.WriteLine("READY");
    await Console.In.ReadLineAsync();
    await hub.Send(browser, new { name = "record_stop" });
    lock (steps) File.WriteAllText(recordFile, JsonSerializer.Serialize(new Flow { Name = "Recorded", Steps = Flow.Tidy(steps) }));
    return 0;
}
if (Arg("--play") is { } flowFile)
{
    var flow = JsonSerializer.Deserialize<Flow>(File.ReadAllText(flowFile))!;
    for (int n = 1, times = int.Parse(Arg("--times") ?? "1"); n <= times; n++)
    {
        var played = await new Player(hub, browser, user, Console.WriteLine).Run(flow.Steps);
        Console.WriteLine($"{(played.Ok ? "PLAYED" : "FAILED")} {n}: {played.Answer}");
        if (!played.Ok) return 1;
    }
    return 0;
}
try
{
    AgentResult r;
    if (Arg("--agents") == "1" && saved is null)
        r = await new Agent(model, hub, browser, search, user, Console.WriteLine, new AgentOptions { BrowserSearchUrl = searchPage }).Run(task!);
    else
    {
        var skills = new FileStore<Skill>(Arg("--skills") ?? "no-skills");
        var job = saved ?? new Job { Goal = task!, Skills = [.. Skills.For(task!, skills.Load()).Select(k => $"{k.Name}. {k.When}\n{k.Advice}")] };
        Job last = job;
        var team = new Team(model, hub, browser, search, user, Say, j => { last = j; if (jobFile is not null) File.WriteAllText(jobFile, JsonSerializer.Serialize(j)); }, teamOptions);
        r = await team.Continue(job);
        if (r.Ok && Arg("--save") is { } saveFile) File.WriteAllText(saveFile, JsonSerializer.Serialize(new Flow { Name = last.Goal, Steps = Flow.Tidy(last.Steps.SelectMany(s => s.Flow)) }));
        if (r.Ok && args.Contains("--learn")) skills.Save(await Skills.Draft(model, last));
        if (jobFile is not null) File.Delete(jobFile);
    }
    Console.WriteLine($"{(r.Ok ? "DONE" : "NOT DONE")} after {r.Steps} steps: {r.Answer}");
    return r.Ok ? 0 : 1;
}
catch (Exception e) when (e is ModelException or BrowserException) { Console.WriteLine("ERROR: " + e.Message); return 1; }

using System.Text.Json;
using Diffra.Connect.Hosts;
using Diffra.Protocol;

namespace Diffra.Connect.Sinks;

/// <summary>
/// Issue trackers. There is one open issue for each repository and workflow, found by its title. Trouble while it is
/// open becomes a comment on it. Diffra never closes one: a quiet commit after it does not mean it was looked at.
/// </summary>
internal static class Trackers
{
    private static readonly string[] JiraFields = ["summary"];

    public static IReadOnlyList<Sink> All { get; } =
    [
        Tracker("github-issues", "GitHub Issues", "GITHUB_TOKEN", GitHub),
        Tracker("gitlab-issues", "GitLab issues", "GITLAB_TOKEN", GitLab),
        Tracker("jira", "Jira Cloud", "JIRA_URL JIRA_EMAIL JIRA_TOKEN JIRA_PROJECT [JIRA_ISSUE_TYPE]", Jira),
        Tracker("linear", "Linear", "LINEAR_API_KEY LINEAR_TEAM_ID", Linear),
        Tracker("asana", "Asana", "ASANA_TOKEN ASANA_PROJECT", Asana),
        Tracker("youtrack", "YouTrack", "YOUTRACK_URL YOUTRACK_TOKEN YOUTRACK_PROJECT", YouTrack),
    ];

    private static Sink Tracker(string name, string service, string needs, Func<SinkCall, Task<string?>> send) => new(name, service, needs, AttentionLevel.Act, send) { DefaultBranchOnly = true };

    private static string Title(SinkCall call) => $"Diffra: {call.Message.Repository} {call.Message.Workflow} needs action";

    private static async Task<string?> GitHub(SinkCall call)
    {
        var api = GitHubApi.For(call.Variables, call.Client);
        var issues = $"repos/{call.Message.Repository}/issues";
        var open = (await api.Pages(issues + "?state=open&labels=diffra").ConfigureAwait(false)).FirstOrDefault(issue => GitHubActions.Text(issue, "title") == Title(call));
        return GitHubActions.Text(
            open.ValueKind == JsonValueKind.Object
                ? await api.Post($"{issues}/{open.GetProperty("number")}/comments", new { body = call.Message.Markdown }).ConfigureAwait(false)
                : await api.Post(issues, new { title = Title(call), body = call.Message.Markdown, labels = Sink.Tags }).ConfigureAwait(false),
            "html_url");
    }

    private static async Task<string?> GitLab(SinkCall call)
    {
        var api = GitLabMergeRequests.For(call.Variables, call.Client, call.Need("GITLAB_TOKEN"));
        var issues = $"projects/{Uri.EscapeDataString(call.Message.Repository)}/issues";
        var open = (await api.Pages(issues + "?state=opened&labels=diffra").ConfigureAwait(false)).FirstOrDefault(issue => GitHubActions.Text(issue, "title") == Title(call));
        if (open.ValueKind == JsonValueKind.Object)
        {
            await api.Post($"{issues}/{open.GetProperty("iid")}/notes", new { body = call.Message.Markdown }).ConfigureAwait(false);
            return GitHubActions.Text(open, "web_url");
        }

        return GitHubActions.Text(await api.Post(issues, new { title = Title(call), description = call.Message.Markdown, labels = "diffra" }).ConfigureAwait(false), "web_url");
    }

    private static async Task<string?> Jira(SinkCall call)
    {
        var (address, project) = (call.Need("JIRA_URL").TrimEnd('/'), call.Need("JIRA_PROJECT"));
        var api = call.Api(address, Api.Header("Authorization", Api.BasicValue(call.Need("JIRA_EMAIL"), call.Need("JIRA_TOKEN"))));
        var found = await api.Post("rest/api/3/search/jql", new { jql = $"project = \"{project.Replace("\"", string.Empty, StringComparison.Ordinal)}\" AND labels = diffra AND statusCategory != Done", fields = JiraFields, maxResults = 100 }).ConfigureAwait(false);
        var open = found.GetProperty("issues").EnumerateArray().FirstOrDefault(issue => GitHubActions.Text(GitHubActions.Member(issue, "fields"), "summary") == Title(call));
        var key = GitHubActions.Text(open, "key");

        // Version 2 takes the text as it is. {noformat} keeps Jira from reading it as wiki markup.
        var text = "{noformat}\n" + call.Message.Text.Replace("{noformat}", string.Empty, StringComparison.OrdinalIgnoreCase) + "\n{noformat}";
        if (key is not null)
        {
            await api.Post($"rest/api/2/issue/{key}/comment", new { body = text }).ConfigureAwait(false);
        }
        else
        {
            key = GitHubActions.Text(await api.Post("rest/api/2/issue", new { fields = new { project = new { key = project }, issuetype = new { name = call.Variables["JIRA_ISSUE_TYPE"] ?? "Task" }, summary = Title(call), description = text, labels = Sink.Tags } }).ConfigureAwait(false), "key");
        }

        return $"{address}/browse/{key}";
    }

    private static async Task<string?> Linear(SinkCall call)
    {
        var api = call.Api("https://api.linear.app", Api.Header("Authorization", call.Need("LINEAR_API_KEY")));
        async Task<JsonElement> Ask(string query, object variables)
        {
            var answer = await api.Post("graphql", new { query, variables }).ConfigureAwait(false);
            return GitHubActions.Member(answer, "errors") is { ValueKind: JsonValueKind.Array } errors ? throw new ApiException("Linear: " + (GitHubActions.Text(errors[0], "message") ?? "the request failed")) : answer.GetProperty("data");
        }

        var team = call.Need("LINEAR_TEAM_ID");
        var found = await Ask("query($team: ID!, $title: String!) { issues(filter: { team: { id: { eq: $team } }, title: { eq: $title }, state: { type: { nin: [\"completed\", \"canceled\"] } } }) { nodes { id url } } }", new { team, title = Title(call) }).ConfigureAwait(false);
        if (found.GetProperty("issues").GetProperty("nodes").EnumerateArray().FirstOrDefault() is { ValueKind: JsonValueKind.Object } open)
        {
            await Ask("mutation($input: CommentCreateInput!) { commentCreate(input: $input) { success } }", new { input = new { issueId = GitHubActions.Text(open, "id"), body = call.Message.Markdown } }).ConfigureAwait(false);
            return GitHubActions.Text(open, "url");
        }

        var made = await Ask("mutation($input: IssueCreateInput!) { issueCreate(input: $input) { issue { url } } }", new { input = new { teamId = team, title = Title(call), description = call.Message.Markdown } }).ConfigureAwait(false);
        return GitHubActions.Text(made.GetProperty("issueCreate").GetProperty("issue"), "url");
    }

    private static async Task<string?> Asana(SinkCall call)
    {
        var project = call.Need("ASANA_PROJECT");
        var api = call.Api("https://app.asana.com/api/1.0", Api.Bearer(call.Need("ASANA_TOKEN")));
        var found = await api.Get($"tasks?project={Uri.EscapeDataString(project)}&completed_since=now&limit=100&opt_fields=name,permalink_url").ConfigureAwait(false);
        var open = found.GetProperty("data").EnumerateArray().FirstOrDefault(task => GitHubActions.Text(task, "name") == Title(call));
        if (open.ValueKind == JsonValueKind.Object)
        {
            await api.Post($"tasks/{GitHubActions.Text(open, "gid")}/stories", new { data = new { text = call.Message.Text } }).ConfigureAwait(false);
            return GitHubActions.Text(open, "permalink_url");
        }

        var made = await api.Post("tasks?opt_fields=permalink_url", new { data = new { name = Title(call), notes = call.Message.Text, projects = new[] { project } } }).ConfigureAwait(false);
        return GitHubActions.Text(made.GetProperty("data"), "permalink_url");
    }

    private static async Task<string?> YouTrack(SinkCall call)
    {
        var address = call.Need("YOUTRACK_URL").TrimEnd('/');
        var api = call.Api(address, Api.Bearer(call.Need("YOUTRACK_TOKEN")));
        var project = await api.Get($"api/admin/projects/{Uri.EscapeDataString(call.Need("YOUTRACK_PROJECT"))}?fields=id,shortName").ConfigureAwait(false);
        var query = Uri.EscapeDataString($"project: {{{GitHubActions.Text(project, "shortName")}}} #Unresolved summary: \"{Title(call)}\"");
        var open = (await api.Get($"api/issues?query={query}&fields=idReadable,summary").ConfigureAwait(false)).EnumerateArray().FirstOrDefault(issue => GitHubActions.Text(issue, "summary") == Title(call));
        var id = GitHubActions.Text(open, "idReadable");
        if (id is not null)
        {
            await api.Post($"api/issues/{id}/comments", new { text = call.Message.Markdown }).ConfigureAwait(false);
        }
        else
        {
            id = GitHubActions.Text(await api.Post("api/issues?fields=idReadable", new { project = new { id = GitHubActions.Text(project, "id") }, summary = Title(call), description = call.Message.Markdown }).ConfigureAwait(false), "idReadable");
        }

        return $"{address}/issue/{id}";
    }
}

using Diffra.Connect.Hosts;

namespace Diffra.Connect;

/// <summary>Every CI host and code host the program knows (docs/ci-hosts.md).</summary>
public static class HostList
{
    /// <summary>The CI hosts, in the order they are looked for. One that copies another's variables comes before it.</summary>
    public static IReadOnlyList<CiHost> Ci { get; } =
    [
        new GiteaActions(), new GitHubActions(), new Woodpecker(), new GitLabCi(), new AzurePipelines(), new BitbucketPipelines(),
        new Jenkins(), new CircleCi(), new Buildkite(), new Drone(), .. VariableHost.All,
    ];

    public static IReadOnlyList<CodeHost> Code { get; } = [new GitHubPullRequests(), new GitLabMergeRequests(), new AzureRepos(), new BitbucketPullRequests(), new GiteaPullRequests()];

    /// <summary>The named CI host, or the one this job runs on, or null.</summary>
    public static CiHost? FindCi(string? name, Variables variables) =>
        name is null ? Ci.FirstOrDefault(host => host.Detects(variables)) : Ci.FirstOrDefault(host => host.Name == name);

    /// <summary>
    /// The named code host; or the one of the same name as the CI host; or the one the repository's address belongs to,
    /// for a CI host that builds other hosts' repositories.
    /// </summary>
    public static CodeHost? FindCode(string? name, string? ci, string? remote)
    {
        if (name is not null || Code.Any(host => host.Name == ci))
        {
            return Code.FirstOrDefault(host => host.Name == (name ?? ci));
        }

        var address = Remote.Parse(remote);
        return Code.FirstOrDefault(host => address?.Host switch
        {
            "github.com" => host.Name == "github",
            "bitbucket.org" => host.Name == "bitbucket",
            "dev.azure.com" or "ssh.dev.azure.com" => host.Name == "azure-devops",
            { } domain when domain.Contains("gitlab", StringComparison.Ordinal) => host.Name == "gitlab",
            { } domain when domain.Contains("gitea", StringComparison.Ordinal) || domain.Contains("forgejo", StringComparison.Ordinal) || domain == "codeberg.org" => host.Name == "gitea",
            _ => false,
        });
    }
}

/// <summary>Where a repository is, from its git address.</summary>
public sealed record Remote(string Host, string Repository)
{
    /// <summary>Reads <c>https://host/owner/name.git</c>, <c>ssh://git@host/owner/name</c> and <c>git@host:owner/name.git</c>.</summary>
    public static Remote? Parse(string? address)
    {
        if (string.IsNullOrEmpty(address))
        {
            return null;
        }

        string host, path;
        if (address.Contains("://", StringComparison.Ordinal))
        {
            if (!Uri.TryCreate(address, UriKind.Absolute, out var uri))
            {
                return null;
            }

            (host, path) = (uri.Host, uri.AbsolutePath);
        }
        else if (address.Split(':', 2) is [var left, var right] && left.Contains('@', StringComparison.Ordinal))
        {
            (host, path) = (left.Split('@')[^1], right);
        }
        else
        {
            return null;
        }

        path = path.Trim('/');
        path = path.EndsWith(".git", StringComparison.Ordinal) ? path[..^4] : path;
        return host.Length == 0 || path.Length == 0 ? null : new Remote(host.ToLowerInvariant(), path);
    }
}

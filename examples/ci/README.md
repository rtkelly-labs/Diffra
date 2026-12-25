# Diffra on other CI hosts

One working configuration for each host, all doing the same: a job runs the tests and records them, and a last job compares, comments and stores. GitHub has its own [Action](../../docs/github-action.md).

| File | Host |
| --- | --- |
| [`gitlab-ci.yml`](gitlab-ci.yml) | GitLab CI/CD |
| [`azure-pipelines.yml`](azure-pipelines.yml) | Azure Pipelines |
| [`bitbucket-pipelines.yml`](bitbucket-pipelines.yml) | Bitbucket Pipelines |
| [`Jenkinsfile`](Jenkinsfile) | Jenkins |
| [`circleci.yml`](circleci.yml) | CircleCI |
| [`buildkite.yml`](buildkite.yml) | Buildkite |
| [`drone.yml`](drone.yml) | Drone |
| [`woodpecker.yml`](woodpecker.yml) | Woodpecker |
| [`gitea.yml`](gitea.yml) | Gitea and Forgejo Actions |

They install the two tools with `dotnet tool install`, which needs the packages on a feed the job can read. Each release also has archives that need no .NET. The root file is assumed to have a `tests` dataset in the project `main`.

The syntax of these files is checked in CI. They have not been run on the hosts themselves.

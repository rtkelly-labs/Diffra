# CI hosts and code hosts

`diffra` runs anywhere. This page is about [`diffra-connect`](connect.md), which knows what each CI host
calls things. A **CI host** runs the job; a **code host** has the pull request.

## CI hosts

`diffra-connect env` reads the commit, branch, pull request, workflow and job from the host's variables.
Hosts with a credential listed can also give the run's job times to `run-file`.

| Name | Host | Job times need |
| --- | --- | --- |
| `github` | GitHub Actions | `GITHUB_TOKEN` with `actions: read` |
| `gitlab` | GitLab CI/CD | `GITLAB_TOKEN` with `read_api` |
| `azure-devops` | Azure Pipelines | `SYSTEM_ACCESSTOKEN` mapped into the step |
| `bitbucket` | Bitbucket Pipelines | `BITBUCKET_TOKEN` with pipeline read |
| `gitea` | Gitea and Forgejo Actions | `GITHUB_TOKEN`, on a server that lists a run's jobs |
| `jenkins` | Jenkins | `JENKINS_USER`, `JENKINS_TOKEN` and the Pipeline: Stage View plugin |
| `circleci` | CircleCI | `CIRCLE_TOKEN` |
| `buildkite` | Buildkite | `BUILDKITE_API_TOKEN` with `read_builds` |
| `drone` | Drone | `DRONE_TOKEN` |
| `woodpecker`, `teamcity`, `travis`, `appveyor`, `semaphore`, `cirrus`, `bitrise`, `codefresh`, `codebuild`, `gocd`, `harness` | Woodpecker, TeamCity, Travis CI, AppVeyor, Semaphore, Cirrus CI, Bitrise, Codefresh, AWS CodeBuild, GoCD, Harness | Not read |

Any other host works by setting the [`DIFFRA_` variables](connect.md#what-the-workflow-can-state).

## Code hosts

| Name | Comment | Check | Credential |
| --- | --- | --- | --- |
| `github` | Issue comment | Check run | `GITHUB_TOKEN` or `GH_TOKEN` |
| `gitlab` | Merge request note | Commit status | `GITLAB_TOKEN` with `api` |
| `azure-devops` | Closed thread | Pull request status | `SYSTEM_ACCESSTOKEN` |
| `bitbucket` | Comment, without HTML | Build status | `BITBUCKET_TOKEN` |
| `gitea` | Issue comment | Commit status | `GITEA_TOKEN`, `FORGEJO_TOKEN` or `GITHUB_TOKEN` |

Only GitHub has a neutral check. The others show success, with what was found in the text.

A CI host that is not also a code host, such as CircleCI, uses the one the repository's address belongs to.
For a server under its own name, pass `--code-host`.

## The same three steps everywhere

```bash
eval "$(diffra-connect env --format shell)"             # in every job
diffra record --name tests                              # then keep .git/diffra/entries as an artifact

diffra-connect fetch                                    # in the last job
diffra compare --entries collected/test -o diffra-result
diffra-connect comment diffra-result
diffra-connect check diffra-result
diffra-connect publish diffra-result/record.json
```

Working configurations for each host are in [`examples/ci/`](../examples/ci/).

## How far this is tested

Each host is tested against answers written from its public documentation, not against the live service.
GitHub is the only one Diffra itself runs on. Treat the first run on another host as a trial.

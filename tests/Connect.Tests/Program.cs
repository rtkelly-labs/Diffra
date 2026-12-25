using Diffra.Connect.Tests;
using Diffra.Testing;

var suite = new Suite("connect");
ApiTests.Add(suite);
GitHubTests.Add(suite);
CommandTests.Add(suite);
ActionTests.Add(suite);
HostTests.Add(suite);
SinkTests.Add(suite);
return suite.Run(args);

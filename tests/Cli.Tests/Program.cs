using Diffra.Cli.Tests;
using Diffra.Testing;

var suite = new Suite("cli");
HistoryTests.Add(suite);
CommandTests.Add(suite);
McpTests.Add(suite);
PromiseTests.Add(suite);
return suite.Run(args);

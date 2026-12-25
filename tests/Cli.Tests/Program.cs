using Diffra.Cli.Tests;
using Diffra.Testing;

var suite = new Suite("cli");
HistoryTests.Add(suite);
CommandTests.Add(suite);
return suite.Run(args);

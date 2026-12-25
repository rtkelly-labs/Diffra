using Diffra.Engine.Tests;
using Diffra.Testing;

var suite = new Suite("engine");
RuleTests.Add(suite);
ComparisonTests.Add(suite);
NoiseTests.Add(suite);
RecordTests.Add(suite);
ReportTests.Add(suite);
return suite.Run(args);

using Diffra.Testing;
using Diffra.Web.Tests;

var suite = new Suite("web");
SourceTests.Add(suite);
PartTests.Add(suite);
return suite.Run(args);

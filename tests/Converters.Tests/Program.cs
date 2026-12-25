using Diffra.Converters.Tests;
using Diffra.Testing;

var suite = new Suite("converters");
ArchFormatTests.Add(suite);
PlatformTests.Add(suite);
TestResultFormatTests.Add(suite);
FindingFormatTests.Add(suite);
CoverageFormatTests.Add(suite);
TableFormatTests.Add(suite);
TimingAndProfileTests.Add(suite);
InventoryAndContractTests.Add(suite);
return suite.Run(args);

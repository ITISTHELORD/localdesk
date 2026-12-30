using System.Text;
namespace LocalDesk;
// A portable source-only handoff. Never run or restore model-generated projects on the host.
// The user can inspect and run this bundle in an independently configured isolated VM.
internal static class GeneratedTestBundle
{
    internal static string Export(string root,string answer){
        var blocks=ChatAnswerChecks.Blocks(answer);
        var source=blocks.Where(ChatAnswerChecks.IsSource).ToArray();
        var tests=blocks.Where(ChatAnswerChecks.IsTest).ToArray();
        if(source.Length==0||tests.Length==0)throw new IOException("No separate C# implementation and unit test blocks were detected.");
        if(source.Length+tests.Length>24||source.Sum(x=>x.Length)+tests.Sum(x=>x.Length)>150000)throw new IOException("Test bundle exceeds size bounds.");
        if(!tests.All(x=>x.Contains("using Xunit",StringComparison.Ordinal)||x.Contains("[Fact]",StringComparison.Ordinal)||x.Contains("[Theory]",StringComparison.Ordinal)))
            throw new IOException("Source-only test export currently supports xUnit blocks.");
        string folder=Path.Combine(root,"generated-test-bundles",DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        string production=Path.Combine(folder,"Production"),testing=Path.Combine(folder,"Tests");
        Directory.CreateDirectory(production);Directory.CreateDirectory(testing);
        for(int i=0;i<source.Length;i++)File.WriteAllText(Path.Combine(production,$"Source{i}.cs"),source[i]);
        for(int i=0;i<tests.Length;i++)File.WriteAllText(Path.Combine(testing,$"Tests{i}.cs"),tests[i]);
        File.WriteAllText(Path.Combine(production,"Production.csproj"),"""
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net9.0</TargetFramework>
    <Nullable>enable</Nullable>
  </PropertyGroup>
</Project>
""");
        // Fixed host-owned project; do not use model-supplied scripts, commands, package names or project files.
        File.WriteAllText(Path.Combine(testing,"GeneratedTests.csproj"),"""
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net9.0</TargetFramework>
    <IsTestProject>true</IsTestProject>
    <IsPackable>false</IsPackable>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../Production/Production.csproj" />
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.12.0" />
    <PackageReference Include="xunit" Version="2.9.3" />
    <PackageReference Include="xunit.runner.visualstudio" Version="2.8.2" />
  </ItemGroup>
</Project>
""");
        File.WriteAllText(Path.Combine(folder,"README.txt"),"UNTRUSTED generated code and tests. No tests have been executed.\nReview all source before use. Copy this folder to a disposable isolated VM with no host shares, secrets or network access during execution. Install the trusted .NET 9 SDK and obtain the pinned packages separately before disconnecting. Run dotnet test Tests/GeneratedTests.csproj --no-restore only inside the isolated environment after a trusted offline restore. Do not execute the generated code or restore untrusted projects on the host. Use a bounded guest-side execution time, disable network and all host integration, and discard the VM after testing. Do not mount writable host folders, clipboard, credentials, or other sensitive data. A passing test run is not proof of correctness; inspect test coverage and failure paths. This export does not configure or launch a sandbox.");
        return folder;
    }
    internal static void Check(string root){
        string fence=new((char)96,3);
        string dir=Export(root,fence+"csharp\npublic class Fixture {}\n"+fence+"\n"+fence+"csharp\nusing Xunit;\npublic class Tests { [Fact] public void Test() { Assert.True(true); } }\n"+fence);
        if(Directory.GetFiles(dir,"*",SearchOption.AllDirectories).Length!=5||!File.Exists(Path.Combine(dir,"Production","Production.csproj"))||!File.ReadAllText(Path.Combine(dir,"Tests","GeneratedTests.csproj")).Contains("ProjectReference")||!File.ReadAllText(Path.Combine(dir,"README.txt")).Contains("No tests have been executed"))throw new IOException("Generated test bundle fixture failed.");
        Directory.Delete(dir,true);
    }
}

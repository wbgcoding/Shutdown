using System;
using System.CodeDom.Compiler;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.CSharp;
using Xunit;

namespace Shutdown.Tests
{
    /// <summary>
    /// Runs the real build.bat in a small project of its own. A stand-in for dotnet copies the source into the exe
    /// and can change the source right after, like someone saving a file while the build runs.
    /// </summary>
    [Trait("Layer", "Integration")]
    public sealed class BuildScriptTests : IDisposable
    {
        const string FakeDotnet = @"
using System;
using System.IO;
static class P
{
    static int Main()
    {
        const string source = @""src\Shutdown\Program.cs"", output = @""src\Shutdown\bin\Release\net48"";
        Directory.CreateDirectory(output);
        File.Copy(source, Path.Combine(output, ""Shutdown.exe""), true);
        string change = Environment.GetEnvironmentVariable(""CHANGE_DURING_BUILD"");
        if (!string.IsNullOrEmpty(change)) File.WriteAllText(source, change);
        return 0;
    }
}";

        readonly string _root = Path.Combine(Path.GetTempPath(), "ShutdownBuild" + Guid.NewGuid().ToString("N"));
        string Project => Path.Combine(_root, "Projekt für Tests");
        string Tools => Path.Combine(_root, "tools");
        string Source => Path.Combine(Project, @"src\Shutdown\Program.cs");
        string Exe => Path.Combine(Project, @"dist\Shutdown.exe");

        public BuildScriptTests()
        {
            string repo = RepoRoot();
            Directory.CreateDirectory(Path.Combine(Project, "tools"));
            Directory.CreateDirectory(Path.GetDirectoryName(Source));
            Directory.CreateDirectory(Tools);
            File.Copy(Path.Combine(repo, "build.bat"), Path.Combine(Project, "build.bat"));
            File.Copy(Path.Combine(repo, @"tools\build-stamp.ps1"), Path.Combine(Project, @"tools\build-stamp.ps1"));
            File.WriteAllText(Source, "first");
            using (var compiler = new CSharpCodeProvider())
            {
                var result = compiler.CompileAssemblyFromSource(
                    new CompilerParameters { GenerateExecutable = true, OutputAssembly = Path.Combine(Tools, "dotnet.exe") }, FakeDotnet);
                Assert.False(result.Errors.HasErrors, string.Join("\n", result.Errors.Cast<CompilerError>()));
            }
        }

        public void Dispose() => Directory.Delete(_root, true);

        [Fact]
        public void A_source_changed_while_the_build_runs_is_built_by_the_next_call()
        {
            Build("second");
            Assert.Equal("first", File.ReadAllText(Exe));

            string output = Build();

            Assert.DoesNotContain("up to date", output);
            Assert.Equal("second", File.ReadAllText(Exe));
        }

        [Fact]
        public void An_unchanged_project_is_not_built_again()
        {
            Assert.DoesNotContain("up to date", Build());
            Assert.Contains("up to date", Build());
        }

        string Build(string changeDuringBuild = null)
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c \"\"" + Path.Combine(Project, "build.bat") + "\" 2>&1\"")
            {
                WorkingDirectory = Project,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true
            };
            start.EnvironmentVariables["PATH"] = Tools + ";" + start.EnvironmentVariables["PATH"];
            start.EnvironmentVariables["LOCALAPPDATA"] = Path.Combine(_root, "local");
            start.EnvironmentVariables["NOPAUSE"] = "1";
            start.EnvironmentVariables["FORCE"] = "";
            start.EnvironmentVariables["CHANGE_DURING_BUILD"] = changeDuringBuild ?? "";
            using (var process = Process.Start(start))
            {
                var output = process.StandardOutput.ReadToEndAsync();
                if (!process.WaitForExit(120000))
                {
                    process.Kill();
                    Assert.Fail("build.bat did not end");
                }
                Assert.True(process.ExitCode == 0, output.Result);
                return output.Result;
            }
        }

        /// <summary>The test run may work on a copy of the assembly outside the repo, so the path of this source file counts.</summary>
        static string RepoRoot([CallerFilePath] string file = null)
        {
            var dir = new FileInfo(file).Directory;
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "build.bat"))) dir = dir.Parent;
            Assert.True(dir != null, "build.bat not found above " + file);
            return dir.FullName;
        }
    }
}

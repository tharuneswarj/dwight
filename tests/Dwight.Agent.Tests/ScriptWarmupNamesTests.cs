using System;
using System.IO;
using Xunit;

namespace Dwight.Agent.Tests
{
  /// <summary>The warm-up retry must know the "language not loaded yet" exception by each Rhino's name for it. Rhino 9 renamed it, and all
  /// three script tools failed in a fresh Rhino 9 until a script component had been computed (v1.1 gate, 19 Dec 2026).</summary>
  public class ScriptWarmupNamesTests
  {
    [Theory]
    [InlineData("CodeLanguageNotFoundException")]   // Rhino 8
    [InlineData("LanguageMissingException")]        // Rhino 9
    public void The_warm_up_knows_the_exception_by_name(string name)
    {
      var dir = AppContext.BaseDirectory;
      while (dir != null && !File.Exists(Path.Combine(dir, "Dwight.sln"))) dir = Path.GetDirectoryName(dir);
      Assert.NotNull(dir);
      var source = File.ReadAllText(Path.Combine(dir, "Dwight", "Agent", "GhRunScript.cs"));
      Assert.Contains("exception.StartsWith(\"" + name + "\", StringComparison.Ordinal)", source);
    }
  }
}

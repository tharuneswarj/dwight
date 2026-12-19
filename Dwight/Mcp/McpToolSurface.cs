using System;
using System.Collections.Generic;
using System.Linq;
using Dwight.Agent;
using Dwight.Direct;

namespace Dwight.Mcp
{
  /// <summary>
  /// WHAT THE SERVER SERVES (ADR-111, superseding ADR-109 point 3): the direct tools, and since v1.1 step 5 (Brief GF) only
  /// them - one family, as the chat's direct turn holds. The catalogue's reads are reached through them (FoldCore); its guarded
  /// builders (build_region, propose_scaffold, get_scaffold_map, set_value) stay with the verbs, the guarded chat and the Scaffold
  /// panel. GH-free, so the published list is asserted without Grasshopper.
  /// </summary>
  internal static class McpToolSurface
  {
    public static IReadOnlyList<ToolDescriptor> All() => DirectToolCatalog.All();

    public static bool IsDirect(string name) => DirectToolCatalog.Knows(name);

    public static bool Knows(string name) => DirectToolCatalog.Knows(name);

    /// <summary>Does the call change the document or run the solution? Such calls run one at a time.</summary>
    public static bool Acts(string name) => DirectToolCatalog.Acts(name);

    public static ToolDescriptor Find(string name) =>
      string.IsNullOrWhiteSpace(name) ? null : All().FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));
  }
}

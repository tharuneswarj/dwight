using System;

namespace Dwight.Direct
{
  /// <summary>
  /// Which tools the API-mode chat's typed turn holds (v1.1 step 1, ADR-112 proposed): "direct" (the default) gives it the same gh_
  /// tools an MCP client has, with no card; "guarded" keeps the 1.0 chat, read-only until a card is approved. Read at each message,
  /// through <see cref="Normalise"/>, so a hand-edited or missing value is the default. GH-free.
  /// </summary>
  internal static class ChatToolsMode
  {
    public const string Direct = "direct";
    public const string Guarded = "guarded";

    public static string Normalise(string value) =>
      string.Equals((value ?? "").Trim(), Guarded, StringComparison.OrdinalIgnoreCase) ? Guarded : Direct;

    public static bool IsDirect(string value) => Normalise(value) == Direct;
  }
}

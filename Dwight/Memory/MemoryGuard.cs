using System;
using System.Text.RegularExpressions;

namespace Dwight.Memory
{
  /// <summary>
  /// THE SENSITIVE-DATA FILTER (phase 15, Brief GO; Tharun's ruling: secrets are never saved). Run on every dw_memory write. It refuses
  /// what is a secret by shape - API keys, tokens, private-key blocks, and Dwight's own MCP token - and says what it found, never the
  /// value. Personal data and company-confidential details are not a shape: the tool description and the guidelines tell the model to
  /// ask the person first. GH-free.
  /// </summary>
  internal static class MemoryGuard
  {
    private static readonly (string What, Regex Shape)[] Shapes =
    {
      ("an Anthropic API key", new Regex(@"sk-ant-[A-Za-z0-9_\-]{10,}", RegexOptions.CultureInvariant)),
      ("an API key (sk-...)", new Regex(@"\bsk-(?:proj-)?[A-Za-z0-9_\-]{16,}", RegexOptions.CultureInvariant)),
      ("a Google API key", new Regex(@"\bAIza[0-9A-Za-z_\-]{30,}", RegexOptions.CultureInvariant)),
      ("a GitHub token", new Regex(@"\b(?:ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{20,}|\bgithub_pat_[A-Za-z0-9_]{20,}", RegexOptions.CultureInvariant)),
      ("a Slack token", new Regex(@"\bxox[abposr]-[A-Za-z0-9\-]{10,}", RegexOptions.CultureInvariant)),
      ("an AWS access key", new Regex(@"\bAKIA[0-9A-Z]{16}\b", RegexOptions.CultureInvariant)),
      ("a private key", new Regex(@"-----BEGIN [A-Z ]*PRIVATE KEY-----", RegexOptions.CultureInvariant)),
      // A long run of key-like characters right after a word that names a secret ("token: 3f9a...", "password = hunter2hunter2").
      ("a secret after the word key, token, secret or password", new Regex(
        @"(?i)\b(?:api[ _-]?key|key|token|secret|password|passwd|pwd|licen[cs]e[ _-]?key)\b\s*(?:is|=|:)\s*[""']?[A-Za-z0-9+/_\-\.=]{16,}", RegexOptions.CultureInvariant)),
      ("a password", new Regex(@"(?i)\b(?:password|passwd|pwd)\b\s*(?:is|=|:)\s*\S{6,}", RegexOptions.CultureInvariant)),
    };

    /// <summary>Null when the text may be saved; else what was found (never the value itself).</summary>
    public static string Check(string text, string mcpToken = null)
    {
      if (string.IsNullOrEmpty(text)) return null;
      if (!string.IsNullOrEmpty(mcpToken) && mcpToken.Length >= 8 && text.IndexOf(mcpToken, StringComparison.Ordinal) >= 0)
        return "Dwight's MCP token";
      foreach (var s in Shapes) if (s.Shape.IsMatch(text)) return s.What;
      return null;
    }

    /// <summary>The refusal a model reads, so it can tell the person plainly.</summary>
    public static string Refusal(string found) =>
      "Not saved: the text holds what looks like " + found + ". Secrets are never kept in memory. Leave it out, or describe it " +
      "without the value (e.g. \"the client's key is in their password manager\").";
  }
}

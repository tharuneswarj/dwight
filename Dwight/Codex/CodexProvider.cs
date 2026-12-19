using System;
using System.Collections.Generic;
using System.Threading;
using Dwight.ClaudeCode;
using Dwight.Llm;

namespace Dwight.Codex
{
  /// <summary>
  /// Brief GS: the verbs' provider on Run on: Codex. One instance is one request's thread on the shared app-server: the system text is the
  /// thread's developer instructions, the first message is the request's conversation with the schema asked for in words (Codex's own
  /// output schema is strict mode, which Dwight's schemas were not written for), and a repair goes into the same thread. The answer is the
  /// reply's text; <see cref="StructuredOutput"/> pulls the JSON object out of it, validates it and repairs once, as for any prompt-only
  /// provider. No usage and no ledger line: the run is on the user's own ChatGPT plan.
  /// </summary>
  internal sealed class CodexProvider : ILlmProvider
  {
    private readonly Func<CancellationToken, CodexHost> _host;
    private readonly string _cwd;
    private CodexHost _on;
    private string _thread;
    private int _consumed;

    public CodexProvider(string modelId, string cwd, Func<CancellationToken, CodexHost> host = null)
    {
      ModelId = modelId ?? "";
      _cwd = cwd;
      _host = host ?? (c => CodexHub.Get(c));
    }

    public string ModelId { get; }
    public ProviderCapability Capability => ProviderCapability.PromptOnly;
    public bool StructuredArrivesAsText => true;
    public bool SendsForcedTool => false;
    public bool ThinksWhileForced => false;
    public bool KeepsHistoryAppendOnly => false;

    public LlmResponse Send(LlmRequest request, CancellationToken cancel = default)
    {
      if (request == null) throw new ArgumentNullException(nameof(request));
      cancel.ThrowIfCancellationRequested();
      string text;
      if (_thread == null || _on == null || !_on.Alive)
      {
        _on = _host(cancel);
        var model = ModelId;
        if (string.IsNullOrEmpty(model)) { try { model = CodexProtocol.PickModel(null, _on.ModelList(cancel)); } catch (OperationCanceledException) { throw; } catch { model = null; } }
        _thread = _on.StartThread(model, _cwd, request.System, null, null, cancel);
        text = ClaudeCodeProvider.FirstMessage(request, null, request.StructuredSchemaJson);
      }
      else text = ClaudeCodeProvider.Later(request.Messages, _consumed);

      var turn = _on.Ask(_thread, text, null, cancel);
      _consumed = (request.Messages?.Count ?? 0) + 1;
      if (turn.IsError) throw new LlmException(CodexProtocol.ErrorSentence(turn.Error));
      return new LlmResponse
      {
        StopReason = "end_turn",
        Blocks = new List<LlmBlock> { LlmBlock.TextBlock(turn.Answer ?? "") },
        Usage = new LlmUsage(),
      };
    }
  }
}

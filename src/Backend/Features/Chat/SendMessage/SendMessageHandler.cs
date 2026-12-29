using NauAssist.Backend.Features.Mail.Client;
using NauAssist.Backend.Features.Mail.Newsletters;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Mediator;
using Microsoft.Extensions.Logging;
using NauAssist.Backend.Features.Agent;
using NauAssist.Backend.Features.Infrastructure.Llm;

namespace NauAssist.Backend.Features.Chat.SendMessage;

public sealed class SendMessageHandler : IStreamCommandHandler<SendMessageRequest, SseEvent>
{
    private const int HistoryWindow = 15;

    /// <summary>So viele der neuesten Fotos sieht das Modell; jedes geht mit jeder Anfrage erneut hinaus.</summary>
    private const int MaxImagesInContext = 4;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly MessageRepository _messages;
    private readonly AgentRunner _runner;
    private readonly ChatContextCutoff _cutoff;
    private readonly ChatTurnContext _turn;
    private readonly Func<DateTimeOffset> _clock;
    private readonly ILogger<SendMessageHandler> _logger;
    private readonly ChatViewBuilder? _views;

    public SendMessageHandler(
        MessageRepository messages,
        AgentRunner runner,
        ChatContextCutoff cutoff,
        ChatTurnContext turn,
        Func<DateTimeOffset> clock,
        ILogger<SendMessageHandler> logger,
        ChatViewBuilder? views = null)
    {
        _views = views;
        _messages = messages;
        _runner = runner;
        _cutoff = cutoff;
        _turn = turn;
        _clock = clock;
        _logger = logger;
    }

    public async IAsyncEnumerable<SseEvent> Handle(
        SendMessageRequest request,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var userMessageAt = _clock();
        await _messages.AddAsync(
            new Message(0, request.SessionId, MessageRole.User, request.UserText, null, false, userMessageAt),
            ct,
            request.Images);
        _turn.Begin(userMessageAt);

        var cutoffTime = await _cutoff.ComputeAsync(request.SessionId, ct);
        var recent = await _messages.GetSinceAsync(request.SessionId, cutoffTime, HistoryWindow, ct);
        var ordered = recent.Reverse().ToList();
        if (ChatTurnContext.HasUnpromptedAssistantMessage(ordered, windowTruncated: recent.Count >= HistoryWindow))
        {
            _turn.MarkUntrustedContentSeen();
        }
        var history = await BuildHistoryAsync(ordered, ct);

        var view = request.View is not null && _views is not null ? await _views.BuildAsync(request.View, ct) : null;

        var accumulated = new StringBuilder();
        IReadOnlyList<SlotInfo>? lastProposals = null;
        List<NewsletterSender> newsletters = [];
        var terminated = false;

        try
        {
            await foreach (var ev in _runner.HandleAsync(history, ct, view, request.DraftAccountId).WithCancellation(ct))
            {
                switch (ev)
                {
                    case TokenEvent t:
                        accumulated.Append(t.Text);
                        yield return new SseToken(t.Text);
                        break;
                    case ToolStartedEvent ts:
                        yield return new SseToolStarted(ts.Name);
                        break;
                    case ToolFinishedEvent tf:
                        yield return new SseToolFinished(tf.Name, tf.Ok);
                        break;
                    case ProposalsEvent p:
                        lastProposals = p.Slots;
                        yield return new SseProposals(p.Slots);
                        break;
                    case NewslettersEvent n:
                        // Mehrere Aufrufe in einem Lauf ergeben eine gemeinsame Karte.
                        newsletters = newsletters.Concat(n.Newsletters)
                            .GroupBy(s => (s.AccountId, s.Address.ToLowerInvariant()))
                            .Select(g => g.First() with { Selected = g.Any(s => s.Selected) }).ToList();
                        yield return new SseNewsletters(newsletters);
                        break;
                    case DraftEvent d:
                        yield return new SseDraft(d.Text, d.Subject, d.Recipient, d.IsNew);
                        break;
                    case DoneEvent:
                    {
                        var id = await PersistAssistantAsync(
                            request.SessionId, accumulated.ToString(), CardJson(lastProposals, newsletters), incomplete: false, ct);
                        terminated = true;
                        yield return new SseDone(id);
                        yield break;
                    }
                    case ErrorEvent e:
                    {
                        var id = await PersistAssistantAsync(
                            request.SessionId, accumulated.ToString(), CardJson(lastProposals, newsletters), incomplete: true, ct);
                        _logger.LogWarning("AgentRunner Error: {Message} (msg-id {Id})", e.Message, id);
                        terminated = true;
                        yield return new SseError(e.Message, e.CorrelationId);
                        yield break;
                    }
                }
            }
        }
        finally
        {
            if (!terminated)
            {
                // Abbruch (Stopp, Herunterfahren) oder Ausnahme: Teiltext trotzdem sichern.
                // Das Lauf-Token ist dann schon ausgelöst, deshalb CancellationToken.None.
                await PersistAssistantAsync(
                    request.SessionId, accumulated.ToString(), CardJson(lastProposals, newsletters), incomplete: true, CancellationToken.None);
            }
        }
    }

    /// <summary>Die Karte unter der Antwort: Terminvorschläge als Liste oder <c>{"newsletters": […], "proposals": […]}</c>.</summary>
    private static string? CardJson(IReadOnlyList<SlotInfo>? proposals, IReadOnlyList<NewsletterSender> newsletters) =>
        newsletters.Count > 0 ? JsonSerializer.Serialize(new { newsletters, proposals }, JsonOptions)
        : proposals is null ? null
        : JsonSerializer.Serialize(proposals, JsonOptions);

    private async Task<long> PersistAssistantAsync(
        string sessionId,
        string content,
        string? cardJson,
        bool incomplete,
        CancellationToken ct)
    {
        var saved = await _messages.AddAsync(
            new Message(0, sessionId, MessageRole.Assistant, content, cardJson, incomplete, _clock()),
            ct);
        return saved.Id;
    }

    /// <summary>Verlauf fürs Sprachmodell, mit den neuesten Fotos.</summary>
    private async Task<List<LlmMessage>> BuildHistoryAsync(IReadOnlyList<Message> ordered, CancellationToken ct)
    {
        var history = ordered.Select(MapToLlmMessage).ToList();
        var ids = await _messages.GetImageIdsAsync(ordered.Select(m => m.Id).ToList(), ct);
        if (ids.Count == 0) return history;

        // Ein Foto kann einen Screenshot fremder Nachrichten zeigen.
        _turn.MarkUntrustedContentSeen();
        var remaining = MaxImagesInContext;
        for (var i = ordered.Count - 1; i >= 0; i--)
        {
            var all = ids[ordered[i].Id].ToList();
            if (all.Count == 0) continue;

            var images = new List<LlmImage>();
            foreach (var id in all.Take(remaining))
            {
                if (await _messages.GetImageAsync(id, ct) is { } image) images.Add(image);
            }
            remaining -= images.Count;

            var note = images.Count == all.Count
                ? $"[{all.Count} Foto(s) angehängt]"
                : $"[{all.Count} Foto(s) geschickt, davon hier noch {images.Count} beigefügt]";
            history[i] = history[i] with
            {
                Content = $"{history[i].Content}\n{note}".Trim(),
                Images = images.Count > 0 ? images : null,
            };
        }
        return history;
    }

    private static LlmMessage MapToLlmMessage(Message m) => m.Role switch
    {
        MessageRole.User => new LlmMessage("user", m.Content),
        MessageRole.Assistant => new LlmMessage("assistant", m.Content),
        _ => throw new InvalidOperationException($"Unbekannte MessageRole {m.Role}"),
    };
}

using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta;
using Anthropic.Models.Beta.Messages;

namespace Messiah.App;

/// <summary>One question to Claude through Anthropic's official library. The key comes from Settings (kept with DPAPI).</summary>
internal static class ClaudeAsk
{
    // Models that accept a server-side fallback when a safety check declines (the same call is then answered by another model).
    private static readonly string[] WithFallback = { "claude-opus-5-5", "claude-opus-5", "claude-sonnet-5-5", "claude-fable-5-1", "claude-fable-5-2" };

    public static async Task<string> Run(string key, string model, string system, string user)
    {
        var client = new AnthropicClient { ApiKey = key };
        var request = new MessageCreateParams
        {
            Model = model,
            MaxTokens = 16000,
            System = system,
            Messages = [new BetaUserMessageParam { Content = user }],
        };
        if (WithFallback.Contains(model))
            request = request with
            {
                Betas = [AnthropicBeta.ServerSideFallback2026_07_01],
                Fallbacks = new Default(),
            };
        BetaMessage response;
        try { response = await client.Beta.Messages.Create(request); }
        catch (AnthropicUnauthorizedException) { throw new InvalidOperationException("Claude не прие ключа. Провери го в Настройки → Помощник."); }
        catch (AnthropicNotFoundException) { throw new InvalidOperationException($"Няма модел „{model}“. Провери името в Настройки → Помощник."); }
        catch (AnthropicRateLimitException) { throw new InvalidOperationException("Твърде много питания към Claude. Опитай след малко."); }
        catch (AnthropicApiException ex) { throw new InvalidOperationException("Claude върна грешка: " + ex.Message); }
        catch (HttpRequestException ex) { throw new InvalidOperationException("Няма връзка с Claude: " + ex.Message); }

        if (response.StopReason == "refusal")
            throw new InvalidOperationException("Claude отказа да отговори на този въпрос.");
        var text = string.Join("\n", response.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(b => b.Text)).Trim();
        return text.Length > 0 ? text : throw new InvalidOperationException("Claude върна празен отговор.");
    }
}

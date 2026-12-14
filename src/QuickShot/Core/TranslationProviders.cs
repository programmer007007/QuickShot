namespace QuickShot.Core;

/// <summary>Static catalogue of built-in translation providers and their sensible defaults.</summary>
public sealed record TranslationProviderInfo(
    TranslationProviderKind Kind,
    string DisplayName,
    TranslationProtocol Protocol,
    string DefaultBaseUrl,
    string DefaultModel,
    string KeyUrl,
    bool RequiresApiKey,
    string Description)
{
    /// <summary>Label for the link that opens the provider's key/install page.</summary>
    public string KeyLinkText => Kind switch
    {
        TranslationProviderKind.Ollama => "Install Ollama",
        TranslationProviderKind.CustomOpenAICompatible => string.Empty,
        _ => "Get an API key",
    };
}

/// <summary>The providers QuickShot knows out of the box.</summary>
public static class TranslationProviders
{
    /// <summary>All providers in the order shown in Settings.</summary>
    public static IReadOnlyList<TranslationProviderInfo> All { get; } = new TranslationProviderInfo[]
    {
        new(TranslationProviderKind.OpenRouter, "OpenRouter", TranslationProtocol.OpenAICompatible,
            "https://openrouter.ai/api/v1", "google/gemini-3-flash-preview", "https://openrouter.ai/keys", true,
            "One key for hundreds of models. A good default for screenshots."),
        new(TranslationProviderKind.OpenAI, "OpenAI", TranslationProtocol.OpenAICompatible,
            "https://api.openai.com/v1", "gpt-5.4-mini", "https://platform.openai.com/api-keys", true,
            "OpenAI GPT vision models."),
        new(TranslationProviderKind.Anthropic, "Anthropic (Claude)", TranslationProtocol.Anthropic,
            "https://api.anthropic.com/v1", "claude-haiku-5-5", "https://console.anthropic.com/settings/keys", true,
            "Anthropic Claude vision models."),
        new(TranslationProviderKind.GoogleGemini, "Google Gemini", TranslationProtocol.GoogleGemini,
            "https://generativelanguage.googleapis.com/v1beta", "gemini-3-flash-preview", "https://aistudio.google.com/apikey", true,
            "Gemini models through Google AI Studio."),
        new(TranslationProviderKind.Groq, "Groq", TranslationProtocol.OpenAICompatible,
            "https://api.groq.com/openai/v1", "qwen/qwen3.8-27b", "https://console.groq.com/keys", true,
            "Very fast hosted inference with vision models."),
        new(TranslationProviderKind.Mistral, "Mistral AI", TranslationProtocol.OpenAICompatible,
            "https://api.mistral.ai/v1", "mistral-small-latest", "https://console.mistral.ai/api-keys", true,
            "Mistral multimodal models."),
        new(TranslationProviderKind.DeepSeek, "DeepSeek", TranslationProtocol.OpenAICompatible,
            "https://api.deepseek.com", "deepseek-v4-flash-vision-exp", "https://platform.deepseek.com/api_keys", true,
            "DeepSeek multimodal models."),
        new(TranslationProviderKind.XAI, "xAI (Grok)", TranslationProtocol.OpenAICompatible,
            "https://api.x.ai/v1", "grok-4.7", "https://console.x.ai", true,
            "xAI Grok vision models."),
        new(TranslationProviderKind.Together, "Together AI", TranslationProtocol.OpenAICompatible,
            "https://api.together.xyz/v1", "Qwen/Qwen3.5-9B", "https://api.together.ai/settings/api-keys", true,
            "Hosted open-weight vision models."),
        new(TranslationProviderKind.Cerebras, "Cerebras", TranslationProtocol.OpenAICompatible,
            "https://api.cerebras.ai/v1", "qwen-3.8-27b", "https://cloud.cerebras.ai", true,
            "Fast hosted inference with vision models."),
        new(TranslationProviderKind.Ollama, "Ollama (local)", TranslationProtocol.OpenAICompatible,
            "http://localhost:11434/v1", "qwen2.5vl:7b", "https://ollama.com/download", false,
            "Runs on your PC. No API key needed; pull the model first with \"ollama pull qwen2.5vl:7b\"."),
        new(TranslationProviderKind.CustomOpenAICompatible, "Custom (OpenAI-compatible)", TranslationProtocol.OpenAICompatible,
            string.Empty, string.Empty, string.Empty, false,
            "Any endpoint that supports /chat/completions with image_url content (a gateway, proxy or self-hosted server)."),
    };

    /// <summary>Looks up a provider.</summary>
    public static TranslationProviderInfo Get(TranslationProviderKind kind)
    {
        foreach (var info in All)
            if (info.Kind == kind) return info;
        throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown translation provider.");
    }

    /// <summary>Index of a provider in <see cref="All"/>, or -1.</summary>
    public static int IndexOf(TranslationProviderKind kind)
    {
        for (int i = 0; i < All.Count; i++)
            if (All[i].Kind == kind) return i;
        return -1;
    }
}

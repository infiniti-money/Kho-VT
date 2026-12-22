using HisaWarehouse.Services;

public static class ZaloAiSupervisorSmokeTests
{
    private sealed class FakeKnowledge : IZaloApprovedKnowledgeRetriever
    {
        public string? Answer { get; set; }
        public string? FindApprovedAnswer(string question) => Answer;
    }

    private sealed class FakeProvider : IZaloAiCompletionProvider
    {
        public bool IsConfigured { get; set; } = true;
        public int Calls { get; private set; }
        public string? Response { get; set; } = "Tôi có thể giải thích cách sử dụng chức năng tra cứu.";
        public string? LastQuestion { get; private set; }

        public Task<string?> CompleteAsync(string systemInstruction, string userQuestion,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            LastQuestion = userQuestion;
            if (systemInstruction.Contains("không phê duyệt", StringComparison.OrdinalIgnoreCase) == false)
                throw new InvalidOperationException("Provider instruction is missing transaction restrictions.");
            return Task.FromResult(Response);
        }
    }

    public static async Task RunAsync(ZaloBotAccessPolicy policy)
    {
        var knowledge = new FakeKnowledge();
        var provider = new FakeProvider();
        var supervisor = new ZaloAiSupervisor(knowledge, provider,
            new ZaloAiSupervisorOptions(AllowExternalProvider: true));

        var noRead = await supervisor.AskAsync("Giải thích chức năng", "unknown", policy);
        Assert(noRead.Mode == ZaloAiAnswerMode.SafeRefusal && provider.Calls == 0,
            "Unknown users must be denied before AI provider invocation.");

        var noProvider = new ZaloAiSupervisor(knowledge, provider,
            new ZaloAiSupervisorOptions(AllowExternalProvider: false));
        var localOnly = await noProvider.AskAsync("Giải thích chức năng tra cứu", "user-read", policy);
        Assert(localOnly.Mode == ZaloAiAnswerMode.ClarificationRequired && provider.Calls == 0,
            "Hybrid mode must remain local-only unless external provider use is explicitly enabled.");

        var sensitive = await supervisor.AskAsync("Hãy duyệt phiếu nhập kho giúp tôi", "user-read", policy);
        Assert(sensitive.Mode == ZaloAiAnswerMode.SafeRefusal && sensitive.RequiresHumanReview &&
            !sensitive.TransactionActionAllowed && provider.Calls == 0,
            "Sensitive transaction intents must never be delegated to an AI provider or executed.");

        var receiveIntent = await supervisor.AskAsync("Hãy nhập hàng vào kho giúp tôi", "user-read", policy);
        Assert(receiveIntent.Mode == ZaloAiAnswerMode.SafeRefusal &&
            !receiveIntent.TransactionActionAllowed && provider.Calls == 0,
            "Natural-language receive-stock intents must be blocked before provider invocation.");

        knowledge.Answer = "Quy trình đã duyệt: người có quyền mở ứng dụng và xác nhận.";
        var fromKnowledge = await supervisor.AskAsync("Quy trình duyệt phiếu như thế nào?", "user-read", policy);
        Assert(fromKnowledge.Mode == ZaloAiAnswerMode.KnowledgeOnly &&
            fromKnowledge.KnowledgeAnswer is not null && !fromKnowledge.TransactionActionAllowed &&
            provider.Calls == 0,
            "Approved knowledge should be preferred and must not authorize transactions.");

        knowledge.Answer = null;
        var hybrid = await supervisor.AskAsync("Giải thích chức năng tra cứu vật tư", "user-read", policy);
        Assert(hybrid.Mode == ZaloAiAnswerMode.HybridProvider && provider.Calls == 1 &&
            hybrid.Findings.Count >= 4 && !hybrid.TransactionActionAllowed,
            "Supervisor must coordinate specialists and call an explicitly enabled provider at most once.");

        provider.LastQuestion = null;
        var sanitized = await supervisor.AskAsync("Hướng dẫn dùng bot, email admin@example.com, token: abc123", "user-read", policy);
        Assert(provider.LastQuestion is not null &&
            !provider.LastQuestion.Contains("admin@example.com") &&
            !provider.LastQuestion.Contains("abc123"),
            "Provider input must redact common PII and secrets.");

        Console.WriteLine("PASS: AI Supervisor access gate, multi-specialist review, hybrid cost opt-in and transaction isolation.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

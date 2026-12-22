using System.Text;
using System.Text.RegularExpressions;

namespace HisaWarehouse.Services;

public enum ZaloAiAgentRole
{
    Supervisor,
    ConversationAnalyst,
    InventoryProcedureExpert,
    KnowledgeCurator,
    QualityEvaluator
}

public enum ZaloAiAnswerMode
{
    KnowledgeOnly,
    HybridProvider,
    ClarificationRequired,
    SafeRefusal
}

public sealed record ZaloAiAgentFinding(
    ZaloAiAgentRole Role,
    string Summary,
    bool RequiresHumanReview);

public sealed record ZaloAiSupervisorResult(
    string Answer,
    ZaloAiAnswerMode Mode,
    IReadOnlyList<ZaloAiAgentFinding> Findings,
    bool RequiresHumanReview,
    bool TransactionActionAllowed,
    string? KnowledgeAnswer);

/// <summary>
/// Optional, provider-neutral text completion contract. Implementations must not
/// receive workbook contents, secrets, raw chat transcripts, or transaction payloads.
/// </summary>
public interface IZaloAiCompletionProvider
{
    bool IsConfigured { get; }
    Task<string?> CompleteAsync(string systemInstruction, string userQuestion,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Retrieval boundary for approved reusable knowledge. Implementations must never
/// return live stock, prices, requests, or movement records from a shadow store.
/// </summary>
public interface IZaloApprovedKnowledgeRetriever
{
    string? FindApprovedAnswer(string question);
}

public sealed class ZaloLearningKnowledgeRetriever : IZaloApprovedKnowledgeRetriever
{
    private readonly ZaloBotLearningService _learning;
    public ZaloLearningKnowledgeRetriever(ZaloBotLearningService learning) => _learning = learning;
    public string? FindApprovedAnswer(string question) => _learning.TryAnswer(question);
}

public interface IZaloAiSpecialist
{
    ZaloAiAgentRole Role { get; }
    ZaloAiAgentFinding Analyze(string question, bool sensitiveIntent);
}

public sealed class ZaloConversationAnalyst : IZaloAiSpecialist
{
    public ZaloAiAgentRole Role => ZaloAiAgentRole.ConversationAnalyst;
    public ZaloAiAgentFinding Analyze(string question, bool sensitiveIntent)
    {
        var enoughContext = question.Contains('?') ||
            question.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 3;
        return new ZaloAiAgentFinding(Role,
            enoughContext ? "Đã nhận diện câu hỏi và ý định hội thoại." : "Cần thêm ngữ cảnh để hiểu ý định.",
            false);
    }
}

public sealed class ZaloInventoryProcedureExpert : IZaloAiSpecialist
{
    public ZaloAiAgentRole Role => ZaloAiAgentRole.InventoryProcedureExpert;
    public ZaloAiAgentFinding Analyze(string question, bool sensitiveIntent)
    {
        var procedure = Regex.IsMatch(question, @"\b(quy trình|quy trinh|hướng dẫn|huong dan|cách|cach)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var summary = sensitiveIntent
            ? "Phát hiện ý định nghiệp vụ nhạy cảm; không cấp quyền giao dịch."
            : procedure ? "Câu hỏi thuộc nhóm hướng dẫn quy trình."
            : "Không phát hiện yêu cầu thay đổi dữ liệu nghiệp vụ.";
        return new ZaloAiAgentFinding(Role, summary, sensitiveIntent);
    }
}

public sealed class ZaloKnowledgeCurator : IZaloAiSpecialist
{
    public ZaloAiAgentRole Role => ZaloAiAgentRole.KnowledgeCurator;
    public ZaloAiAgentFinding Analyze(string question, bool sensitiveIntent) =>
        new(Role, "Chỉ truy xuất kiến thức đã phát hành; không lưu dữ liệu động từ kho.xlsx.", false);
}

public sealed class ZaloQualityEvaluator : IZaloAiSpecialist
{
    public ZaloAiAgentRole Role => ZaloAiAgentRole.QualityEvaluator;
    public ZaloAiAgentFinding Analyze(string question, bool sensitiveIntent) =>
        new(Role, "Kiểm tra giới hạn nguồn, quyền và khả năng trả lời an toàn.", sensitiveIntent);
}

public sealed record ZaloAiSupervisorOptions(
    bool AllowExternalProvider = false,
    int MaximumQuestionLength = 1200,
    int MaximumProviderCallsPerRequest = 1);

/// <summary>
/// Multi-specialist AI Supervisor for Zalo. Specialists classify and review the
/// question; only the Supervisor can produce a reply. No specialist receives
/// transaction tools and this service has no workbook writer dependency.
/// External AI is opt-in and disabled by default (cost-controlled hybrid mode).
/// </summary>
public sealed class ZaloAiSupervisor
{
    private static readonly Regex SensitiveIntent = new(
        @"\b(duyệt|duyet|phê duyệt|phe duyet|nhập|nhap|xuất|xuat|ghi nhận|ghi nhan|tạo\s+(?:phiếu|yêu cầu)|tao\s+(?:phieu|yeu cau)|xác nhận|xac nhan|hủy phiếu|huy phieu|xóa phiếu|xoa phieu|đặt hàng|dat hang|sửa tồn|sua ton|điều chỉnh tồn|dieu chinh ton|phân quyền|phan quyen|giá mua|gia mua|đơn giá|don gia|công nợ|cong no|approve|receive stock|issue stock)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly IZaloApprovedKnowledgeRetriever _knowledge;
    private readonly IZaloAiCompletionProvider? _provider;
    private readonly ZaloAiSupervisorOptions _options;
    private readonly IReadOnlyList<IZaloAiSpecialist> _specialists;

    public ZaloAiSupervisor(
        IZaloApprovedKnowledgeRetriever knowledge,
        IZaloAiCompletionProvider? provider = null,
        ZaloAiSupervisorOptions? options = null)
    {
        _knowledge = knowledge ?? throw new ArgumentNullException(nameof(knowledge));
        _provider = provider;
        _options = options ?? new ZaloAiSupervisorOptions();
        _specialists = new IZaloAiSpecialist[]
        {
            new ZaloConversationAnalyst(), new ZaloInventoryProcedureExpert(),
            new ZaloKnowledgeCurator(), new ZaloQualityEvaluator()
        };
        if (_options.MaximumQuestionLength is < 32 or > 4000)
            throw new ArgumentOutOfRangeException(nameof(options), "Giới hạn câu hỏi phải từ 32 đến 4000 ký tự.");
        if (_options.MaximumProviderCallsPerRequest is < 0 or > 1)
            throw new ArgumentOutOfRangeException(nameof(options), "Mỗi yêu cầu chỉ được gọi tối đa một lần tới provider.");
    }

    public async Task<ZaloAiSupervisorResult> AskAsync(
        string question, string actorId, ZaloBotAccessPolicy accessPolicy,
        CancellationToken cancellationToken = default)
    {
        if (accessPolicy is null) throw new ArgumentNullException(nameof(accessPolicy));
        if (!accessPolicy.IsAllowed(actorId, ZaloKhoPermission.ReadInventory))
            return Refuse("Bạn chưa được cấp quyền sử dụng trợ lý Kho-VT.");

        question = NormalizeQuestion(question);
        if (question.Length > _options.MaximumQuestionLength)
            return Refuse("Câu hỏi quá dài. Vui lòng rút gọn nội dung cần hỗ trợ.");

        var sensitive = SensitiveIntent.IsMatch(question);
        var findings = BuildSpecialistFindings(question, sensitive);

        // Retrieval only sees approved, reusable knowledge; never query live business data here.
        var approvedAnswer = _knowledge.FindApprovedAnswer(question);
        if (!string.IsNullOrWhiteSpace(approvedAnswer))
        {
            var answer = sensitive
                ? approvedAnswer.Trim() + "\n\nLưu ý: nội dung này chỉ hướng dẫn. Mọi thao tác duyệt, nhập hoặc xuất phải do người có quyền xác nhận trực tiếp trong Kho-VT."
                : approvedAnswer.Trim();
            return new ZaloAiSupervisorResult(answer, ZaloAiAnswerMode.KnowledgeOnly,
                findings, sensitive, false, approvedAnswer);
        }

        if (sensitive)
        {
            return new ZaloAiSupervisorResult(
                "Yêu cầu này liên quan nghiệp vụ nhạy cảm. Tôi có thể hướng dẫn quy trình đã được duyệt, nhưng không thể quyết định hoặc thực hiện giao dịch. Vui lòng mở Kho-VT để người có thẩm quyền kiểm tra và xác nhận.",
                ZaloAiAnswerMode.SafeRefusal, findings, true, false, null);
        }

        if (!_options.AllowExternalProvider || _options.MaximumProviderCallsPerRequest == 0 ||
            _provider is null || !_provider.IsConfigured)
        {
            return new ZaloAiSupervisorResult(
                "Tôi chưa tìm thấy kiến thức đã được phát hành phù hợp. Vui lòng diễn đạt cụ thể hơn hoặc gửi câu hỏi cho người quản trị kiến thức xem xét.",
                ZaloAiAnswerMode.ClarificationRequired, findings, false, false, null);
        }

        // Only sanitized, bounded question text is sent. Never pass workbook or raw transcript.
        var providerAnswer = await _provider.CompleteAsync(
            BuildSystemInstruction(findings), question, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(providerAnswer))
            return new ZaloAiSupervisorResult(
                "Mô hình chưa đưa ra câu trả lời có thể kiểm chứng. Vui lòng hỏi lại hoặc yêu cầu người quản trị bổ sung kiến thức.",
                ZaloAiAnswerMode.ClarificationRequired, findings, false, false, null);

        var safeAnswer = BoundAnswer(providerAnswer);
        if (SensitiveIntent.IsMatch(safeAnswer))
        {
            return new ZaloAiSupervisorResult(
                "Câu trả lời tự động có dấu hiệu đi vào quyết định nghiệp vụ nhạy cảm nên đã bị chặn. Hãy tham khảo quy trình đã được duyệt hoặc xác nhận trực tiếp trong Kho-VT.",
                ZaloAiAnswerMode.SafeRefusal, findings, true, false, null);
        }

        return new ZaloAiSupervisorResult(safeAnswer, ZaloAiAnswerMode.HybridProvider,
            findings, false, false, null);
    }

    private IReadOnlyList<ZaloAiAgentFinding> BuildSpecialistFindings(string question, bool sensitive) =>
        _specialists.Select(specialist => specialist.Analyze(question, sensitive)).ToArray();

    private static string BuildSystemInstruction(IReadOnlyList<ZaloAiAgentFinding> findings)
    {
        var roles = string.Join("; ", findings.Select(x => $"{x.Role}: {x.Summary}"));
        return "Bạn là trợ lý giải thích của Kho-VT. Trả lời tiếng Việt, ngắn gọn, nêu rõ khi không chắc chắn. " +
            "Không giả lập số liệu tồn kho, giá, phiếu hay lịch sử. Không yêu cầu hoặc tiết lộ bí mật. " +
            "Không phê duyệt, tạo/ghi phiếu, nhập hoặc xuất hàng. Mọi nghiệp vụ phải được người có quyền xác nhận trong ứng dụng Kho-VT. " +
            "kho.xlsx là nguồn dữ liệu nghiệp vụ duy nhất. Vai trò chuyên gia đã rà soát: " + roles;
    }

    private static string NormalizeQuestion(string question)
    {
        if (string.IsNullOrWhiteSpace(question))
            throw new ArgumentException("Vui lòng nhập câu hỏi.", nameof(question));
        if (question.Any(char.IsControl) && question.Any(c => char.IsControl(c) && c is not '\r' and not '\n' and not '\t'))
            throw new ArgumentException("Câu hỏi chứa ký tự không hợp lệ.", nameof(question));
        // Avoid forwarding common credentials and personal contact details to a provider.
        var safe = Regex.Replace(question.Trim(), @"[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}", "[email]", RegexOptions.IgnoreCase);
        safe = Regex.Replace(safe, @"(?<!\d)(?:\+?84|0)\d{8,10}(?!\d)", "[phone]");
        safe = Regex.Replace(safe, @"(?i)(token|api[_ -]?key|mật khẩu|mat khau)\s*[:=]\s*\S+", "$1=[redacted]");
        return safe;
    }

    private static string BoundAnswer(string answer)
    {
        var value = answer.Trim();
        if (value.Length > 3000) value = value[..3000].TrimEnd();
        return value;
    }

    private static ZaloAiSupervisorResult Refuse(string message) =>
        new(message, ZaloAiAnswerMode.SafeRefusal, Array.Empty<ZaloAiAgentFinding>(),
            false, false, null);
}

using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HisaWarehouse.Services;

public enum ZaloKnowledgeSource { Excel, Conversation, Procedure, Error, Report }
public enum ZaloKnowledgeSensitivity { General, BusinessCritical }
public enum ZaloKnowledgeStatus { PendingApproval, Published, Rejected }

public sealed record ZaloKnowledgeCandidate(
    string Id,
    ZaloKnowledgeSource Source,
    ZaloKnowledgeSensitivity Sensitivity,
    string Question,
    string Answer,
    string EvidenceFingerprint,
    DateTimeOffset CreatedAt,
    string CreatedBy);

public sealed record ZaloPublishedKnowledge(
    string Id,
    string Question,
    string Answer,
    ZaloKnowledgeSource Source,
    DateTimeOffset PublishedAt,
    string PublishedBy,
    string EvidenceFingerprint,
    string CreatedBy);

public sealed record ZaloKnowledgeReview(
    IReadOnlyList<ZaloKnowledgeCandidate> Pending,
    IReadOnlyList<ZaloPublishedKnowledge> Published);

/// <summary>
/// Encrypted local knowledge memory. It stores reusable explanations only, never
/// inventory balances, movements, requests, or a shadow copy of kho.xlsx.
/// </summary>
public sealed class ZaloBotKnowledgeStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("HISA-KhoVT-ZaloKnowledge-v1");
    private readonly string _path;
    private static readonly object GlobalGate = new();
    private readonly object _gate = GlobalGate;

    public ZaloBotKnowledgeStore(string? path = null)
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HISA", "QuanLyKho", "Secure");
        _path = path ?? Path.Combine(root, "zalo-knowledge.dpapi");
    }

    public ZaloKnowledgeReview Load()
    {
        lock (_gate)
        {
            if (!File.Exists(_path))
                return new ZaloKnowledgeReview(Array.Empty<ZaloKnowledgeCandidate>(),
                    Array.Empty<ZaloPublishedKnowledge>());
            var encrypted = File.ReadAllBytes(_path);
            var clear = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
            try
            {
                return JsonSerializer.Deserialize<ZaloKnowledgeReview>(clear) ??
                    new ZaloKnowledgeReview(Array.Empty<ZaloKnowledgeCandidate>(),
                        Array.Empty<ZaloPublishedKnowledge>());
            }
            finally { CryptographicOperations.ZeroMemory(clear); }
        }
    }

    public void Save(ZaloKnowledgeReview review)
    {
        ArgumentNullException.ThrowIfNull(review);
        if (review.Pending.Count > 2000 || review.Published.Count > 5000)
            throw new InvalidOperationException("Kho kiến thức vượt giới hạn an toàn.");
        var clear = JsonSerializer.SerializeToUtf8Bytes(review);
        var encrypted = ProtectedData.Protect(clear, Entropy, DataProtectionScope.CurrentUser);
        CryptographicOperations.ZeroMemory(clear);
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(encrypted);
                    stream.Flush(true);
                }
                if (File.Exists(_path)) File.Replace(temp, _path, null);
                else File.Move(temp, _path);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(encrypted);
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
    }
}

/// <summary>
/// Mode B: safe/general learning is published automatically; business-critical
/// learning remains pending until an authorized manager explicitly approves it.
/// </summary>
public sealed class ZaloBotLearningService
{
    private static readonly Regex SensitivePattern = new(
        @"\b(duyệt|duyet|phê duyệt|phe duyet|phiếu|phieu|nhập|nhap|xuất|xuat|ghi nhận|ghi nhan|tồn kho|ton kho|số lượng|so luong|định mức|dinh muc|nhà cung cấp|nha cung cap|giá mua|gia mua|đơn giá|don gia|thanh toán|thanh toan|công nợ|cong no|phân quyền|phan quyen|quyền truy cập|quyen truy cap)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly ZaloBotKnowledgeStore _store;

    public ZaloBotLearningService(ZaloBotKnowledgeStore store) => _store = store;

    public ZaloKnowledgeCandidate Propose(
        ZaloKnowledgeSource source, string question, string answer,
        string evidenceForFingerprint, ZaloBotAccessPolicy accessPolicy, string actorId)
    {
        if (!accessPolicy.IsAllowed(actorId, ZaloKhoPermission.TrainKnowledge))
            throw new UnauthorizedAccessException("Cần quyền TrainKnowledge để đề xuất kiến thức.");
        question = NormalizeContent(question, 500, nameof(question));
        answer = NormalizeContent(answer, 2000, nameof(answer));
        var createdBy = accessPolicy.DisplayNameFor(actorId);
        evidenceForFingerprint = NormalizeContent(evidenceForFingerprint, 4000, nameof(evidenceForFingerprint));

        if (source == ZaloKnowledgeSource.Conversation)
        {
            question = SanitizeConversationText(question);
            answer = SanitizeConversationText(answer);
        }

        // Excel and reports may teach stable structure/interpretation only.
        // Numeric balances, quantities, prices and dated facts stay live in kho.xlsx.
        var combined = question + " " + answer;
        if ((source is ZaloKnowledgeSource.Excel or ZaloKnowledgeSource.Report) &&
            Regex.IsMatch(combined, @"\d|[₫$€]|%", RegexOptions.CultureInvariant))
            throw new InvalidOperationException("Không được lưu số dư, số lượng, giá trị hoặc số liệu báo cáo vào bộ nhớ chatbot; hãy truy vấn trực tiếp kho.xlsx.");
        if (source == ZaloKnowledgeSource.Excel &&
            !Regex.IsMatch(combined, @"\b(sheet|cột|ô|công thức|header)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            throw new InvalidOperationException("Nguồn Excel chỉ được dạy cấu trúc sheet/cột/ô/công thức, không được dạy dữ kiện vật tư.");
        if (source == ZaloKnowledgeSource.Report &&
            !Regex.IsMatch(combined, @"\b(cách đọc|phương pháp|định nghĩa|công thức|chỉ số)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            throw new InvalidOperationException("Nguồn báo cáo chỉ được dạy phương pháp đọc/định nghĩa chỉ số, không lưu kết quả báo cáo.");

        var sensitivity = source is ZaloKnowledgeSource.Procedure or ZaloKnowledgeSource.Excel ||
            SensitivePattern.IsMatch(question) || SensitivePattern.IsMatch(answer)
                ? ZaloKnowledgeSensitivity.BusinessCritical
                : ZaloKnowledgeSensitivity.General;

        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(evidenceForFingerprint)));
        var candidate = new ZaloKnowledgeCandidate(Guid.NewGuid().ToString("N"), source, sensitivity,
            question, answer, fingerprint, DateTimeOffset.UtcNow, createdBy);
        var current = _store.Load();

        if (sensitivity == ZaloKnowledgeSensitivity.General)
        {
            var published = new ZaloPublishedKnowledge(candidate.Id, candidate.Question, candidate.Answer,
                candidate.Source, DateTimeOffset.UtcNow, "AUTO-LEARNING", candidate.EvidenceFingerprint, candidate.CreatedBy);
            _store.Save(current with
            {
                Published = current.Published.Where(x => !SameQuestion(x.Question, question))
                    .Append(published).ToArray(),
                Pending = current.Pending.Where(x => !SameQuestion(x.Question, question)).ToArray()
            });
        }
        else
        {
            _store.Save(current with
            {
                Pending = current.Pending.Append(candidate).ToArray()
            });
        }
        return candidate;
    }

    public bool Review(string candidateId, bool approve, string reviewerId, ZaloBotAccessPolicy accessPolicy)
    {
        if (!accessPolicy.IsAllowed(reviewerId, ZaloKhoPermission.ApproveKnowledge))
            throw new UnauthorizedAccessException("Cần quyền ApproveKnowledge để duyệt kiến thức nghiệp vụ.");
        var reviewer = accessPolicy.DisplayNameFor(reviewerId);
        var current = _store.Load();
        var candidate = current.Pending.FirstOrDefault(x => x.Id == candidateId);
        if (candidate is null) return false;

        var pending = current.Pending.Where(x => x.Id != candidateId).ToArray();
        var published = approve
            ? current.Published.Where(x => !SameQuestion(x.Question, candidate.Question))
                .Append(new ZaloPublishedKnowledge(candidate.Id, candidate.Question, candidate.Answer,
                    candidate.Source, DateTimeOffset.UtcNow, reviewer, candidate.EvidenceFingerprint, candidate.CreatedBy)).ToArray()
            : current.Published;
        _store.Save(current with { Pending = pending, Published = published });
        return true;
    }

    public string? TryAnswer(string question)
    {
        if (string.IsNullOrWhiteSpace(question)) return null;
        var knowledge = _store.Load().Published;
        var query = NormalizeForMatch(question);
        var best = knowledge
            .Select(x => (Entry: x, Score: Similarity(query, NormalizeForMatch(x.Question))))
            .OrderByDescending(x => x.Score).FirstOrDefault();
        return best.Entry is not null && best.Score >= 0.35 ? best.Entry.Answer : null;
    }

    private static string NormalizeContent(string value, int maxLength, string parameter)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > maxLength ||
            value.Any(char.IsControl) && value.Any(c => char.IsControl(c) && c is not '\r' and not '\n' and not '\t'))
            throw new ArgumentException("Nội dung kiến thức trống, quá dài hoặc chứa ký tự điều khiển.", parameter);
        return value.Trim();
    }

    private static string SanitizeConversationText(string value)
    {
        value = Regex.Replace(value, @"[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}", "[email]", RegexOptions.IgnoreCase);
        value = Regex.Replace(value, @"(?<!\d)(?:\+?84|0)\d{8,10}(?!\d)", "[phone]");
        value = Regex.Replace(value, @"(?i)(token|api[_ -]?key|mật khẩu|mat khau)\s*[:=]\s*\S+", "$1=[redacted]");
        return value;
    }

    private static bool SameQuestion(string left, string right) =>
        string.Equals(NormalizeForMatch(left), NormalizeForMatch(right), StringComparison.Ordinal);

    private static string NormalizeForMatch(string value)
    {
        var normalized = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) !=
                System.Globalization.UnicodeCategory.NonSpacingMark)
                builder.Append(char.IsLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : ' ');
        return Regex.Replace(builder.ToString(), @"\s+", " ").Trim();
    }

    private static double Similarity(string left, string right)
    {
        if (left.Length == 0 || right.Length == 0) return 0;
        if (left == right) return 1;
        var a = left.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var b = right.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        if (a.Count == 0 || b.Count == 0) return 0;
        return (double)a.Intersect(b).Count() / a.Union(b).Count();
    }
}

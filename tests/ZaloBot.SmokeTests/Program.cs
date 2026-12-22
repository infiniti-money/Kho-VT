using HisaWarehouse.Services;

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

var grants = new[]
{
    new ZaloBotUserGrant("user-read", "Kho xem", ZaloKhoPermission.ReadInventory),
    new ZaloBotUserGrant("user-approve", "Kho duyệt", ZaloKhoPermission.ReadInventory | ZaloKhoPermission.ApproveRequest),
    new ZaloBotUserGrant("user-ops", "Kho vận hành", ZaloKhoPermission.ReadInventory | ZaloKhoPermission.ReceiveStock | ZaloKhoPermission.IssueStock)
};
var policy = new ZaloBotAccessPolicy(grants);
Assert(!policy.IsAllowed("unknown", ZaloKhoPermission.ReadInventory), "Unknown user must be denied.");
Assert(policy.IsAllowed("user-read", ZaloKhoPermission.ReadInventory), "Read grant missing.");
Assert(!policy.IsAllowed("user-read", ZaloKhoPermission.ApproveRequest), "Read-only user gained approval.");
Assert(policy.IsAllowed("user-approve", ZaloKhoPermission.ApproveRequest), "Approval grant missing.");
Assert(!policy.IsAllowed("user-approve", ZaloKhoPermission.IssueStock), "Approval must not imply issue.");
Assert(policy.IsAllowed("user-ops", ZaloKhoPermission.ReceiveStock), "Receive grant missing.");
Assert(policy.IsAllowed("user-ops", ZaloKhoPermission.IssueStock), "Issue grant missing.");

var path = Path.Combine(Path.GetTempPath(), "hisa-zalo-" + Guid.NewGuid().ToString("N"), "secrets.dpapi");
var store = new ZaloBotSecretStore(path);
store.Save("123456:token-secret", "webhook-secret-strong", grants);
var loaded = store.Load();
Assert(loaded is not null, "DPAPI config did not load.");
Assert(loaded!.BotToken == "123456:token-secret", "Bot token roundtrip failed.");
Assert(loaded.WebhookSecret == "webhook-secret-strong", "Webhook secret roundtrip failed.");
Assert(loaded.Grants.Length == 3, "Grant list roundtrip failed.");
store.Delete();
Assert(store.Load() is null, "Deleted config still exists.");
Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
var knowledgePath = Path.Combine(Path.GetTempPath(), "hisa-zalo-knowledge-" + Guid.NewGuid().ToString("N"), "knowledge.dpapi");
var knowledgeStore = new ZaloBotKnowledgeStore(knowledgePath);
var learning = new ZaloBotLearningService(knowledgeStore);
var general = learning.Propose(ZaloKnowledgeSource.Error,
    "Chatbot trả lời thế nào khi không hiểu câu hỏi?",
    "Chatbot cần hỏi lại một câu ngắn để làm rõ yêu cầu.",
    "trainer", "case-001");
Assert(knowledgeStore.Load().Published.Any(x => x.Id == general.Id),
    "General knowledge should be auto-published in mode B.");
Assert(learning.TryAnswer("Khi bot không hiểu câu hỏi thì sao?") is not null,
    "Published knowledge should be retrievable.");

var sensitive = learning.Propose(ZaloKnowledgeSource.Procedure,
    "Quy trình duyệt phiếu nhập kho như thế nào?",
    "Người có quyền phải mở ứng dụng và xác nhận trực tiếp.",
    "trainer", "procedure-approve-001");
Assert(knowledgeStore.Load().Pending.Any(x => x.Id == sensitive.Id),
    "Business-critical knowledge must remain pending.");
var deniedReview = false;
try { learning.Review(sensitive.Id, approve: true, reviewer: "read-only", hasApprovalPermission: false); }
catch (UnauthorizedAccessException) { deniedReview = true; }
Assert(deniedReview, "Knowledge approval must enforce a separate permission.");
Assert(learning.Review(sensitive.Id, approve: true, reviewer: "warehouse-admin", hasApprovalPermission: true),
    "Authorized reviewer could not approve knowledge.");
Assert(knowledgeStore.Load().Published.Any(x => x.Id == sensitive.Id),
    "Approved knowledge was not published.");

var excelRejected = false;
try { learning.Propose(ZaloKnowledgeSource.Excel, "Tồn mã A01?", "Còn 12 cái.", "trainer", "A01=12"); }
catch (InvalidOperationException) { excelRejected = true; }
Assert(excelRejected, "Workbook facts must never be copied into chatbot memory.");
var schema = learning.Propose(ZaloKnowledgeSource.Excel,
    "Cột nào lưu số lượng yêu cầu?",
    "Cột N trong sheet Phiếu yêu cầu lưu số lượng yêu cầu.",
    "trainer", "workbook-schema-column-n");
Assert(knowledgeStore.Load().Pending.Any(x => x.Id == schema.Id),
    "Excel schema knowledge must require review.");
var reportRejected = false;
try { learning.Propose(ZaloKnowledgeSource.Report, "Tồn kho hôm nay?", "Tổng tồn là 250.", "trainer", "report-250"); }
catch (InvalidOperationException) { reportRejected = true; }
Assert(reportRejected, "Report metrics must remain live in kho.xlsx.");
var conversation = learning.Propose(ZaloKnowledgeSource.Conversation,
    "Làm sao hỏi chatbot?",
    "Liên hệ admin qua admin@example.com hoặc số 0912345678.",
    "trainer", "conversation-redaction");
var safeConversation = knowledgeStore.Load().Published.Single(x => x.Id == conversation.Id);
Assert(!safeConversation.Answer.Contains("admin@example.com") &&
       !safeConversation.Answer.Contains("0912345678"),
    "Conversation PII must be redacted before persistence.");

File.Delete(knowledgePath);
Directory.Delete(Path.GetDirectoryName(knowledgePath)!, recursive: true);
Console.WriteLine("PASS: Zalo access policy, DPAPI stores, mode-B learning, approval gate and workbook-data isolation.");

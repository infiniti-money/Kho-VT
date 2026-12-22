using HisaWarehouse.Services;

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

var grants = new[]
{
    new ZaloBotUserGrant("user-read", "Kho xem", ZaloKhoPermission.ReadInventory),
    new ZaloBotUserGrant("user-approve", "Kho duyệt", ZaloKhoPermission.ReadInventory | ZaloKhoPermission.ApproveRequest),
    new ZaloBotUserGrant("user-ops", "Kho vận hành", ZaloKhoPermission.ReadInventory | ZaloKhoPermission.ReceiveStock | ZaloKhoPermission.IssueStock),
    new ZaloBotUserGrant("user-trainer", "Đào tạo", ZaloKhoPermission.ReadInventory | ZaloKhoPermission.TrainKnowledge),
    new ZaloBotUserGrant("user-knowledge-admin", "Quản trị kiến thức", ZaloKhoPermission.ReadInventory | ZaloKhoPermission.TrainKnowledge | ZaloKhoPermission.ApproveKnowledge)
};
var policy = new ZaloBotAccessPolicy(grants);
Assert(!policy.IsAllowed("unknown", ZaloKhoPermission.ReadInventory), "Unknown user must be denied.");
Assert(!policy.IsAllowed("user-read", ZaloKhoPermission.TrainKnowledge), "Read-only user gained training permission.");
Assert(!policy.IsAllowed("user-trainer", ZaloKhoPermission.ApproveKnowledge), "Training permission must not imply knowledge approval.");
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
Assert(loaded.Grants.Length == grants.Length, "Grant list roundtrip failed.");
store.Delete();
Assert(store.Load() is null, "Deleted config still exists.");
Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
var knowledgePath = Path.Combine(Path.GetTempPath(), "hisa-zalo-knowledge-" + Guid.NewGuid().ToString("N"), "knowledge.dpapi");
var knowledgeStore = new ZaloBotKnowledgeStore(knowledgePath);
var learning = new ZaloBotLearningService(knowledgeStore);
var general = learning.Propose(ZaloKnowledgeSource.Error,
    "Chatbot trả lời thế nào khi không hiểu câu hỏi?",
    "Chatbot cần hỏi lại một câu ngắn để làm rõ yêu cầu.",
    "case-001", policy, "user-trainer");
Assert(knowledgeStore.Load().Published.Any(x => x.Id == general.Id),
    "General knowledge should be auto-published in mode B.");
Assert(learning.TryAnswer("Khi bot không hiểu câu hỏi thì sao?") is not null,
    "Published knowledge should be retrievable.");

var sensitive = learning.Propose(ZaloKnowledgeSource.Procedure,
    "Quy trình duyệt phiếu nhập kho như thế nào?",
    "Người có quyền phải mở ứng dụng và xác nhận trực tiếp.",
    "procedure-approve-001", policy, "user-trainer");
Assert(knowledgeStore.Load().Pending.Any(x => x.Id == sensitive.Id),
    "Business-critical knowledge must remain pending.");
Assert(learning.TryAnswer("Quy trình duyệt phiếu nhập kho như thế nào?") is null,
    "Pending business-critical knowledge must not be visible to the bot.");
var deniedReview = false;
try { learning.Review(sensitive.Id, approve: true, reviewerId: "user-read", accessPolicy: policy); }
catch (UnauthorizedAccessException) { deniedReview = true; }
Assert(deniedReview, "Knowledge approval must enforce a separate permission.");
Assert(learning.Review(sensitive.Id, approve: true, reviewerId: "user-knowledge-admin", accessPolicy: policy),
    "Authorized reviewer could not approve knowledge.");
Assert(knowledgeStore.Load().Published.Any(x => x.Id == sensitive.Id),
    "Approved knowledge was not published.");

var excelRejected = false;
try { learning.Propose(ZaloKnowledgeSource.Excel, "Tồn mã A01?", "Còn 12 cái.", "A01=12", policy, "user-trainer"); }
catch (InvalidOperationException) { excelRejected = true; }
Assert(excelRejected, "Workbook facts must never be copied into chatbot memory.");
var schema = learning.Propose(ZaloKnowledgeSource.Excel,
    "Cột nào lưu số lượng yêu cầu?",
    "Cột N trong sheet Phiếu yêu cầu lưu số lượng yêu cầu.",
    "workbook-schema-column-n", policy, "user-trainer");
Assert(knowledgeStore.Load().Pending.Any(x => x.Id == schema.Id),
    "Excel schema knowledge must require review.");
var reportRejected = false;
try { learning.Propose(ZaloKnowledgeSource.Report, "Tồn kho hôm nay?", "Tổng tồn là 250.", "report-250", policy, "user-trainer"); }
catch (InvalidOperationException) { reportRejected = true; }
Assert(reportRejected, "Report metrics must remain live in kho.xlsx.");
var reportMethod = learning.Propose(ZaloKnowledgeSource.Report,
    "Cách đọc chỉ số tổng hợp?",
    "Đọc định nghĩa chỉ số và kỳ báo cáo trước khi so sánh.",
    "report-methodology", policy, "user-trainer");
Assert(knowledgeStore.Load().Published.Any(x => x.Id == reportMethod.Id),
    "Stable report methodology should be eligible for automatic learning.");
var unauthorizedTraining = false;
try { learning.Propose(ZaloKnowledgeSource.Error, "Câu hỏi phổ thông?", "Cần hỏi lại.", "unauthorized-evidence", policy, "user-read"); }
catch (UnauthorizedAccessException) { unauthorizedTraining = true; }
Assert(unauthorizedTraining, "Read-only users must not submit training knowledge.");
var conversation = learning.Propose(ZaloKnowledgeSource.Conversation,
    "Làm sao hỏi chatbot?",
    "Liên hệ admin qua admin@example.com hoặc số 0912345678.",
    "conversation-redaction", policy, "user-trainer");
var safeConversation = knowledgeStore.Load().Published.Single(x => x.Id == conversation.Id);
Assert(!safeConversation.Answer.Contains("admin@example.com") &&
       !safeConversation.Answer.Contains("0912345678"),
    "Conversation PII must be redacted before persistence.");

File.Delete(knowledgePath);
Directory.Delete(Path.GetDirectoryName(knowledgePath)!, recursive: true);
var ledgerPath = Path.Combine(Path.GetTempPath(), "hisa-zalo-ledger-" + Guid.NewGuid().ToString("N"), "updates.dpapi");
var ledger = new ZaloBotUpdateLedger(ledgerPath);
Assert(!ledger.Contains("chat-1:message-1"), "New Zalo update must not be marked processed.");
ledger.MarkProcessed("chat-1:message-1");
Assert(ledger.Contains("chat-1:message-1"), "Processed update key was not recorded.");
var restoredLedger = new ZaloBotUpdateLedger(ledgerPath);
Assert(restoredLedger.Contains("chat-1:message-1"), "DPAPI replay ledger did not survive restart.");
File.Delete(ledgerPath);
Directory.Delete(Path.GetDirectoryName(ledgerPath)!, recursive: true);

await ZaloAiSupervisorSmokeTests.RunAsync(policy);
Console.WriteLine("PASS: Zalo access policy, DPAPI stores, mode-B learning, approval gate and workbook-data isolation.");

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
Console.WriteLine("PASS: Zalo access policy deny-by-default and DPAPI secret-store roundtrip.");

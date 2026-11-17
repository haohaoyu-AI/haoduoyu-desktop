using Haoduoyu.OriginalUi.Policy;

var origin = RequestPolicy.Origin;
var passed = 0;
void Check(string? url, bool expected)
{
    if (RequestPolicy.IsSettingsDocument(url) != expected)
        throw new Exception("Unexpected settings route classification: " + url);
    passed++;
}

// Canonical routes and equivalent URLSearchParams encodings must be reachable.
foreach (var suffix in new[] {
    "/?page=settings", "/index.html?page=settings", "/?page=settings&tab=workspace",
    "/?tab=security&page=settings#section", "/?%70age=%73ettings", "/?page=settings&unused=a=b"
}) Check(origin + suffix, true);

// The first/last duplicate interpretation must never expose native controls on another page.
foreach (var suffix in new[] {
    "/", "/?page=todos", "/?page=notes", "/?page=Settings", "/?page=settings-extra",
    "/?page=settings+", "/?page=+settings", "/?page=settings%00", "/?page=%2573ettings",
    "/?page", "/?page=", "/?PAGE=settings", "/?page%20=settings", "/#?page=settings",
    "/?tab=settings", "/??page=settings", "/?x=page%3Dsettings", "/?page=todos&page=settings",
    "/?page=settings&page=todos", "/?page=settings&page=settings",
    "/?page=&page=settings", "/?%70age=todos&page=settings", "/?page=settings&%70age=todos",
    "/app.js?page=settings", "/../index.html?page=settings", "/%69ndex.html?page=settings",
    "/?page=%", "/?page=%FF", "/?page=settings\n"
}) Check(origin + suffix, false);

foreach (var url in new string?[] {
    null, "", "about:blank?page=settings", "file:///index.html?page=settings",
    "javascript:page=settings", "https://example.com/?page=settings",
    "http://haoduoyu.original-ui.invalid/?page=settings", origin + ":443/?page=settings",
    "https://haoduoyu.original-ui.invalid.evil/?page=settings",
    "https://user@haoduoyu.original-ui.invalid/?page=settings",
    origin + "/?page=settings&padding=" + new string('x', 8192)
}) Check(url, false);

Console.WriteLine($"PASS settings-route boundary checks={passed}; no GUI or data access");

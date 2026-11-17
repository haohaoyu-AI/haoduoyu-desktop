using System.Text.Json.Nodes;

namespace Haoduoyu.Api;

public sealed record PublicWorkspaceCapability(string ScopeId);

public sealed partial class WorkbenchApi
{
    /// <summary>Checks the public identity and workspace without downloading its content or binding a profile.</summary>
    public async Task<PublicWorkspaceCapability> ProbePublicWorkspaceAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            const string scopeRoute = "/api/v1/workbench-snapshot/scope";
            var first = await ReadPublicProbeAsync(scopeRoute, cancellationToken);
            var identity = await ReadPublicProbeAsync("/api/v1/auth/me", cancellationToken);
            if (identity["publicBusiness"]?.GetValue<bool>() != true || identity["id"]?.GetValue<string>() != "public-business" ||
                identity["localOnly"]?.GetValue<bool>() == true)
                throw new ApiCallException("网站没有返回公开编辑身份。");

            var second = await ReadPublicProbeAsync(scopeRoute, cancellationToken);
            var scope = first["scope_id"]!.GetValue<string>();
            if (scope != second["scope_id"]!.GetValue<string>())
                throw new ApiCallException("网站工作区范围在核对期间发生变化，请稍后重试。");
            return new PublicWorkspaceCapability(scope);
        }
        finally { gate.Release(); }
    }

    private async Task<JsonObject> ReadPublicProbeAsync(string path, CancellationToken cancellationToken)
    {
        var result = await SendCoreAsync("GET", path, null, "", cancellationToken, anonymousRead: true);
        BusinessReadSchema.Validate(path, result);
        return DataOrThrow(result) as JsonObject ?? throw new ApiCallException("网站连接核对缺少资料。");
    }

}

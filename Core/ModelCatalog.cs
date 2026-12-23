using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

public record ProviderRow(Guid Id, Guid Revision, string Configuration, Guid? Credential);
public record ModelSpec(string ModelId, int Context, int Output, decimal Temperature,
    bool Streaming, bool Structured, bool Usage, string Pricing, string Currency,
    decimal? InputPrice, decimal? OutputPrice, decimal? CachePrice, string Instructions);
public record ProviderSpec(string Name, string Address, ModelSpec[] Models);
public record ProviderChange(Guid Id, Guid Revision, ProviderSpec? Spec);
public record ProviderView(Guid Id, Guid Revision, ProviderSpec Spec, bool Configured)
{
    public Dictionary<string,string> ThinkingModes => Spec.Models.ToDictionary(m=>m.ModelId,
        m=>OnlineCompletions.ThinkingMode(Spec.Address,m.ModelId));
}
public class CatalogError(string message) : Exception(message);

public interface ICredentials
{
    bool Available(Guid id, string address);
    void Remove(Guid id);
}

public sealed class ModelCatalog(Profile profile, ICredentials credentials)
{
    internal static ProviderSpec Decode(ProviderRow row) =>
        JsonSerializer.Deserialize<ProviderSpec>(row.Configuration) ?? throw new InvalidDataException();

    public ProviderView[] List()
    {
        using var db = new Store(profile.Database);
        return db.Providers.AsNoTracking().AsEnumerable().Select(row =>
        {
            var spec = Decode(row);
            return new ProviderView(row.Id, row.Revision, spec,
                row.Credential is Guid key && credentials.Available(key, spec.Address));
        }).OrderBy(x => x.Spec.Name).ToArray();
    }

    static bool Invalid(string? text, int limit) => string.IsNullOrWhiteSpace(text) ||
        text.Length > limit || text != text.Trim() || text.Any(char.IsControl);

    static ProviderSpec Validate(ProviderSpec spec)
    {
        if (Invalid(spec.Name, 60)) throw new CatalogError("请输入供应商名称，最多 60 字。");
        if (Invalid(spec.Address, 512) || !Uri.TryCreate(spec.Address, UriKind.Absolute, out var uri)
            || uri.Scheme != "https" || !uri.IsWellFormedOriginalString() || uri.UserInfo.Length != 0
            || spec.Address.IndexOfAny(['?', '#', '@']) >= 0 || uri.IsLoopback)
            throw new CatalogError("请填写 HTTPS 服务根地址，不含账号、密钥、查询参数或片段。");
        if (spec.Models is null || spec.Models.Length > 100) throw new CatalogError("每家最多 100 个模型。");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var model in spec.Models)
        {
            if (model is null || Invalid(model.ModelId, 160) || model.ModelId.Any(char.IsWhiteSpace)
                || !ids.Add(model.ModelId)) throw new CatalogError("模型 ID 不能为空、含空格或重复。");
            if (model.Context is < 2 or > 100000000 || model.Output < 1 || model.Output >= model.Context
                || model.Temperature is < 0 or > 2 || model.Instructions is null or { Length: > 2000 })
                throw new CatalogError("请核对上下文、输出上限、温度及内置指令说明。");
            if (model.Currency is not ("CNY" or "USD") ||
                new[] { model.InputPrice, model.OutputPrice, model.CachePrice }.Any(p => p is < 0 or > 100000000
                    || p != decimal.Round(p ?? 0, 8) && p.HasValue))
                throw new CatalogError("价格需为非负数，最多 8 位小数。");
            if (model.Pricing switch
            {
                "unknown" or "free" => model.InputPrice != null || model.OutputPrice != null || model.CachePrice != null,
                "priced" or "ceiling" => model.InputPrice == null || model.OutputPrice == null ||
                    (model.InputPrice == 0 && model.OutputPrice == 0 && !(model.CachePrice > 0)),
                _ => true
            }) throw new CatalogError("请填写输入、输出价格，免费模型请明确选择零价。");
        }
        return spec with { Address = uri.AbsoluteUri.TrimEnd('/') };
    }

    static ProviderRow Current(Store db, Guid id, Guid revision) =>
        db.Providers.Find(id) is { } row && row.Revision == revision ? row :
            throw new CatalogError("配置已变化，请刷新后重新核对。");

    public ModelSpec[] Models(Guid id, Guid revision)
    {
        using var db = new Store(profile.Database);
        return Decode(Current(db, id, revision)).Models;
    }

    public Guid CreatePreset(ProviderPreset preset, Guid credential)
    {
        if (ProviderDirectory.Match(preset.Address)!=preset || !credentials.Available(credential,preset.Address))
            throw new CatalogError("凭据与供应商不匹配。");
        return Save(new(Guid.Empty,Guid.Empty,new(preset.Name,preset.Address,[])), credential);
    }

    public Guid Save(ProviderChange change) => Save(change,null);

    Guid Save(ProviderChange change, Guid? initial)
    {
        var spec = Validate(change.Spec ?? throw new CatalogError("缺少配置。"));
        Guid? obsolete = null;
        var id = Writes.Run(profile, db =>
        {
            var old = change.Id == Guid.Empty && change.Revision == Guid.Empty ? null :
                Current(db, change.Id, change.Revision);
            if (db.Providers.AsEnumerable().Any(p => p.Id != change.Id &&
                string.Equals(Decode(p).Name, spec.Name, StringComparison.OrdinalIgnoreCase)))
                throw new CatalogError("供应商名称已存在。");
            var key = old?.Credential ?? initial;
            if (old != null && Decode(old).Address != spec.Address) { obsolete = key; key = null; }
            var next = new ProviderRow(old?.Id ?? Guid.NewGuid(), Guid.NewGuid(), JsonSerializer.Serialize(spec), key);
            if (old == null) db.Providers.Add(next);
            else db.Entry(old).CurrentValues.SetValues(next);
            return next.Id;
        });
        if (obsolete.HasValue) credentials.Remove(obsolete.Value);
        return id;
    }

    public void Delete(Guid id, Guid revision)
    {
        var obsolete = Writes.Run(profile, db =>
        {
            var row = Current(db, id, revision);
            db.Providers.Remove(row);
            return row.Credential;
        });
        if (obsolete.HasValue) credentials.Remove(obsolete.Value);
    }

    // 只能由原生凭据窗口绑定新引用，网页配置不接受引用或密钥。
    public void Bind(Guid id, Guid revision, Guid? key)
    {
        var obsolete = Writes.Run(profile, db =>
        {
            var row = Current(db, id, revision);
            if (key.HasValue && !credentials.Available(key.Value, Decode(row).Address))
                throw new CatalogError("凭据与当前服务不匹配。");
            var previous = row.Credential;
            db.Entry(row).CurrentValues.SetValues(row with { Revision = Guid.NewGuid(), Credential = key });
            return previous;
        });
        if (obsolete.HasValue && obsolete != key) credentials.Remove(obsolete.Value);
    }
}

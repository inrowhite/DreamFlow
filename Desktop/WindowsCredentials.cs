using System.Security.Cryptography;
using System.Text;
using DreamFlow.Core;

namespace DreamFlow;

sealed class WindowsCredentials(Profile profile) : ICredentials
{
    readonly string root = Path.Combine(profile.Root, "Credentials");
    string FileName(Guid id) => Path.Combine(root, $"{id:N}.key");
    static byte[] Entropy(Guid id, string address) => Encoding.UTF8.GetBytes($"DreamFlow/{id:N}/{address}");

    public Guid Protect(string address, string secret)
    {
        if (secret.Length is 0 or > 4096 || secret.Any(c => c < 33 || c > 126))
            throw new CatalogError("请检查密钥长度及空白字符。");
        Directory.CreateDirectory(root);
        var id = Guid.NewGuid();
        var bytes = Encoding.UTF8.GetBytes(secret);
        try
        {
            var encrypted = ProtectedData.Protect(bytes, Entropy(id, address), DataProtectionScope.CurrentUser);
            using var stream = new FileStream(FileName(id), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write(encrypted);
            stream.Flush(true);
            return id;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public bool Available(Guid id, string address)
    {
        try
        {
            var file = new FileInfo(FileName(id));
            if (!file.Exists || file.Length > 16384) return false;
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(file.FullName), Entropy(id, address),
                DataProtectionScope.CurrentUser);
            CryptographicOperations.ZeroMemory(bytes);
            return bytes.Length > 0;
        }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException)
        { return false; }
    }

    public void Remove(Guid id)
    {
        try { File.Delete(FileName(id)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { throw new CatalogError("配置已更新，旧凭据文件清理失败，请检查凭据目录权限并刷新。"); }
    }

    public string Read(Guid id,string address)
    {
        var bytes=ProtectedData.Unprotect(File.ReadAllBytes(FileName(id)), Entropy(id,address),
            DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

#if !PORTABLE
    public void VerifyIsolation(Guid id, string address, string response)
    {
        var secret = ProtectedData.Unprotect(File.ReadAllBytes(FileName(id)), Entropy(id, address),
            DataProtectionScope.CurrentUser);
        try
        {
            if (Encoding.UTF8.GetBytes(response).AsSpan().IndexOf(secret) >= 0)
                throw new InvalidOperationException();
            foreach (var directory in new[] { "Credentials", "Database", "Backups", "Logs" })
            foreach (var path in Directory.EnumerateFiles(Path.Combine(profile.Root, directory), "*", SearchOption.AllDirectories))
            {
                if (File.ReadAllBytes(path).AsSpan().IndexOf(secret) >= 0)
                    throw new InvalidOperationException();
            }
        }
        finally { CryptographicOperations.ZeroMemory(secret); }
    }
#endif
}

record CredentialResult(string Message, Guid? Id=null, Guid? Revision=null, string[]? Models=null);

static class CredentialDialog
{
#if !PORTABLE
    sealed class MockDirectory : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            { Content=new StringContent("""{"data":[{"id":"demo-a"},{"id":"demo-b"},{"id":"demo-b"}]}""") });
    }

#endif
    static async Task<CredentialResult> Fetch(Profile profile, WindowsCredentials vault, Guid id, Guid revision, bool interactive)
    {
        try
        {
            using var client = new HttpClient(
#if !PORTABLE
                !interactive ? new MockDirectory() :
#endif
                new HttpClientHandler { AllowAutoRedirect=false, UseCookies=false });
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var models=await ModelGateway.Discover(profile,id,revision,client,vault.Read,timeout.Token);
            return new(models.Length==0 ? "列表为空，可手动添加模型。" : $"已获取 {models.Length} 个模型，勾选后添加。",
                id, revision, models);
        }
        catch (CatalogError error) { return new(error.Message,id,revision); }
        catch (Exception) { return new("获取失败，请核对本机凭据和网络。",id,revision); }
    }

#if PORTABLE
    public static async Task<CredentialResult> Edit(Form owner, Profile profile, string command)
    {
        const bool interactive = true;
#else
    public static async Task<CredentialResult> Edit(Form owner, Profile profile, string command, bool smoke)
    {
        bool interactive = !smoke;
#endif
        try
        {
            var parts = command.Split(':');
            if (parts.Length != 4 || !Guid.TryParse(parts[1], out var id) || !Guid.TryParse(parts[2], out var revision))
                return new("凭据操作无效。");
            var preset=ProviderDirectory.Presets.SingleOrDefault(p=>p.Code==parts[3]);
            if (preset==null && parts[3] is not ("set" or "clear" or "fetch")) return new("凭据操作无效。");
            var vault = new WindowsCredentials(profile);
            var catalog = new ModelCatalog(profile, vault);
            var provider = preset==null ? catalog.List().SingleOrDefault(p => p.Id == id && p.Revision == revision) :
                new ProviderView(Guid.Empty,Guid.Empty,new(preset.Name,preset.Address,[]),false);
            if (provider == null) return new("配置已变化，请核对后重试。");
            bool supported=ProviderDirectory.Match(provider.Spec.Address)!=null;
            if (parts[3]=="fetch")
            {
                if (!supported || !provider.Configured) return new("请先设置内置供应商密钥。");
                if (interactive && MessageBox.Show(owner,$"使用本机密钥读取以下地址的模型列表？\n{provider.Spec.Address}/models\n不会发送作品或试聊内容。",
                    "读取模型列表", MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)
                    return new("已取消。");
                return await Fetch(profile,vault,id,revision,interactive);
            }
            if (parts[3] == "clear")
            {
                if (interactive && MessageBox.Show(owner, $"移除 {provider.Spec.Name} 的本机凭据？", "移除凭据",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    return new("已取消。");
                catalog.Bind(id, revision, null);
                return new("已移除本机凭据。",id);
            }

            using var dialog = new Form { Text = "DreamFlow · 设置本机凭据", Icon = owner.Icon, ClientSize = new Size(500, 220),
                StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
                MinimizeBox = false, MaximizeBox = false, AutoScaleMode = AutoScaleMode.Dpi };
            var target = new TextBox { Left = 18, Top = 14, Width = 462, Height = 66, ReadOnly = true,
                Multiline = true, ScrollBars = ScrollBars.Vertical, TabStop = false,
                Text = provider.Spec.Name + Environment.NewLine + provider.Spec.Address };
            var label = new Label { Left = 18, Top = 90, AutoSize = true, Text = "API Key · 仅当前 Windows 用户可用，换机需重新配置" };
            var input = new TextBox { Left = 18, Top = 118, Width = 462, UseSystemPasswordChar = true, MaxLength = 4097 };
            var accept = new Button { Left = 280, Top = 166, Width = 96, Height = 34, Text = "仅保存", DialogResult = DialogResult.OK };
            var discover = new Button { Left=18,Top=166,Width=246,Height=34,Text="保存并联网获取模型列表",Visible=supported,DialogResult=DialogResult.Yes };
            var cancel = new Button { Left = 384, Top = 166, Width = 96, Height = 34, Text = "取消", DialogResult = DialogResult.Cancel };
            dialog.Controls.AddRange([target, label, input, accept, cancel, discover]);
            dialog.AcceptButton = accept;
            dialog.CancelButton = cancel;
#if !PORTABLE
            if (smoke) dialog.Shown += (_, _) => dialog.BeginInvoke(() =>
            {
                input.Text = "mock-" + Guid.NewGuid().ToString("N");
                (supported ? discover : accept).PerformClick();
            });
#endif
            var choice=dialog.ShowDialog(owner);
            if (choice is not (DialogResult.OK or DialogResult.Yes)) return new("已取消。");
            var key = vault.Protect(provider.Spec.Address, input.Text);
            input.Clear();
            try
            {
                if (preset==null) catalog.Bind(id, revision, key);
                else id=catalog.CreatePreset(preset,key);
            }
            catch
            {
                using var db = new Store(profile.Database);
                if (db.Providers.Find(id)?.Credential != key) vault.Remove(key);
                throw;
            }
            if (choice==DialogResult.Yes && supported)
            {
                ProviderRow? saved;
                using (var db = new Store(profile.Database)) saved=db.Providers.Find(id);
                if (saved?.Credential!=key) return new("凭据已更新，请刷新。",id);
                return await Fetch(profile,vault,id,saved.Revision,interactive);
            }
            return new("已保存本机凭据。",id);
        }
        catch (CatalogError e) { return new(e.Message); }
        catch (Exception) { return new("凭据操作失败，请检查 Windows 用户及目录权限。"); }
    }
}

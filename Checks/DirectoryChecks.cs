using System.Net;
using DreamFlow.Core;

static class DirectoryChecks
{
    sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token) =>
            Task.FromResult(send(request));
    }

    sealed class TestVault : DreamFlow.Core.ICredentials
    {
        public bool Available(Guid id,string address) => ProviderDirectory.Match(address)!=null;
        public void Remove(Guid id) { }
    }

    static HttpResponseMessage Json(string text) => new(HttpStatusCode.OK) {Content=new StringContent(text)};

    public static async Task Run(Profile profile,Action<bool,string> check)
    {
        var secret=Guid.NewGuid().ToString("N");
        async Task Reject(Func<Task> action,string name)
        {
            try { await action(); throw new InvalidOperationException(name); }
            catch(CatalogError e) { check(!e.Message.Contains(secret),name); }
        }
        check(ProviderDirectory.Presets.Count==5,"five providers");
        var catalog=new ModelCatalog(profile,new TestVault());
        foreach (var preset in ProviderDirectory.Presets)
        {
            var id=catalog.CreatePreset(preset,Guid.NewGuid());
            var row=catalog.List().Single(p=>p.Id==id);
            int requests=0;
            using var client=new HttpClient(new Handler(req=>
            {
                var suffix=requests++==0?"":"?after=last%2Fid";
                if (req.Method!=HttpMethod.Get || req.RequestUri!.AbsoluteUri!=preset.Address+"/models"+suffix ||
                    req.Headers.Authorization?.Parameter!=secret || req.Content!=null) throw new Exception();
                return suffix=="" ? Json("""{"data":[{"id":"abc"},{"id":"abc"}],"has_more":true,"last_id":"last/id"}""") :
                    Json("{\"data\":[{\"id\":\""+secret+"\"},{\"id\":\"models/xyz\"},{\"id\":\"bad id\"}]}");
            }));
            var models=await ModelGateway.Discover(profile,id,row.Revision,client,(_,_)=>secret,default);
            check(requests==2 && models.SequenceEqual(["abc",preset.Code=="gemini"?"xyz":"models/xyz"]),preset.Name+" directory");
            using var late=new HttpClient(new Handler(req=>{
                catalog.Bind(id,row.Revision,Guid.NewGuid());
                return Json("""{"data":[{"id":"old"}]}""");
            }));
            await Reject(()=>ModelGateway.Discover(profile,id,row.Revision,late,(_,_)=>secret,default),"discard stale "+preset.Code);
            catalog.Delete(id,catalog.List().Single(p=>p.Id==id).Revision);
        }
        using var grok=new HttpClient(new Handler(_=>Json("""
            {"data":[{"id":"latest","aliases":[],"context_length":131072,"object":"model","owned_by":"xai"}],"object":"list"}
            """)));
        check((await ProviderDirectory.Discover(grok,"https://api.grok.com/v1",secret,default)).SequenceEqual(["latest"]),
            "Grok public list envelope");
        string address=ProviderDirectory.Presets[0].Address;
        using var empty=new HttpClient(new Handler(_=>Json("""{"data":[]}""")));
        check((await ProviderDirectory.Discover(empty,address,secret,default)).Length==0,"empty directory");
        await Reject(()=>ProviderDirectory.Discover(empty,address+".example",secret,default),"reject arbitrary target");
        foreach (var status in new[]{HttpStatusCode.Redirect,HttpStatusCode.Unauthorized,HttpStatusCode.TooManyRequests})
        {
            using var failure=new HttpClient(new Handler(_=>new(status){Content=new StringContent(secret)}));
            await Reject(()=>ProviderDirectory.Discover(failure,address,secret,default),"directory "+status);
        }
        using var loop=new HttpClient(new Handler(_=>Json("""{"data":[],"has_more":true,"last_id":"repeat"}""")));
        await Reject(()=>ProviderDirectory.Discover(loop,address,secret,default),"repeated cursor");
        using var invalid=new HttpClient(new Handler(_=>Json(secret)));
        await Reject(()=>ProviderDirectory.Discover(invalid,address,secret,default),"malformed directory");
    }
}

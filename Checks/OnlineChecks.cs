using System.Net;
using System.Text.Json;
using DreamFlow.Core;

static class OnlineChecks
{
    sealed class Vault : DreamFlow.Core.ICredentials
    {
        public bool Available(Guid id,string address)=>true;
        public void Remove(Guid id) { }
    }

    sealed class Wire(string secret) : HttpMessageHandler
    {
        public int Count;
        public string Mode="plain";
        public string Address="";
        public bool RequestsValid=true;
        public bool Thinking;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Count++;
            var body=await request.Content!.ReadAsStringAsync(token);
            var json=JsonSerializer.Deserialize<JsonElement>(body);
            bool stream=json.GetProperty("stream").GetBoolean();
            var messages=json.GetProperty("messages");
            RequestsValid &= Mode=="chat" ? json.GetProperty("thinking").GetProperty("type").GetString()==(Thinking?"enabled":"disabled")
                : !json.TryGetProperty("thinking",out _);
            RequestsValid &= request.Method==HttpMethod.Post && request.RequestUri!.AbsoluteUri==Address+"/chat/completions" &&
                request.Headers.Authorization?.Parameter==secret && !body.Contains(secret) &&
                json.GetProperty("model").GetString()=="deepseek-flash" &&
                json.GetProperty(Address.Contains("openai")?"max_completion_tokens":"max_tokens").GetInt32()==(Mode=="chat"?512:256) &&
                (Mode=="chat" ? messages.GetArrayLength()>=2 : messages.GetArrayLength()==1 &&
                    messages[0].GetProperty("content").GetString()!.Contains("OK")) &&
                (stream==(Mode=="stream")) && (!stream || json.GetProperty("stream_options").GetProperty("include_usage").GetBoolean()) &&
                ((Mode=="json")==json.TryGetProperty("response_format",out _));
            if (Thinking) return new(HttpStatusCode.OK){Content=new StringContent("""
                {"choices":[{"message":{"content":"","reasoning_content":"private reasoning"},"finish_reason":"length"}],
                "usage":{"prompt_tokens":107,"completion_tokens":512,"completion_tokens_details":{"reasoning_tokens":512}}}
                """)};
            if (Mode=="redirect") return new(HttpStatusCode.Redirect){Content=new StringContent(secret)};
            if (Mode=="timeout") throw new OperationCanceledException();
            if (Mode=="stream")
                return new(HttpStatusCode.OK){Content=new StringContent("""
                    data: {"choices":[{"delta":{"content":"O"}}]}

                    data: {"choices":[{"delta":{"content":"K"},"finish_reason":"stop"}]}

                    data: {"choices":[],"usage":{"prompt_tokens":15,"completion_tokens":1}}

                    data: [DONE]

                    """)};
            var content=Mode switch { "json"=>"{\"text\":\"OK\"}", "leak"=>secret, _=>"OK" };
            return new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new {
                choices=new[] { new { message=new { content },finish_reason=Mode=="length"?"length":"stop" } },
                usage=Mode=="missing"?null:new { prompt_tokens=12,completion_tokens=4 }
            }))};
        }
    }

    public static async Task Run(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"online"));
        Store.Initialize(p);
        var catalog=new ModelCatalog(p,new Vault());
        var live=new Billing(p,online:true);
        var demo=new Billing(p);
        string secret=Guid.NewGuid().ToString("N");
        using var wire=new Wire(secret);
        using var gateway=new ModelGateway(p,new OnlineCompletions(p,(_,_)=>secret,wire));
        void Reject(Action action,string name)
        {
            try { action(); throw new InvalidOperationException(name); }
            catch(CatalogError) { check(true,name); }
        }
        var model=new ModelSpec("deepseek-flash",8192,512,1,true,true,true,"priced","CNY",3,10,null,"");
        foreach(var preset in ProviderDirectory.Presets.Where(p=>p.Code is "openai" or "deepseek"))
        {
            wire.Address=preset.Address;
            var id=catalog.Save(new(Guid.Empty,Guid.Empty,new(preset.Name,preset.Address,[model])));
            var target=new Target(id,model.ModelId);
            TrialPreview Preview(string mode)=>gateway.Preview(new(Guid.Empty,"actor",target,"private-input","private-extra",
                mode,false,gateway.Read().Turn?.Id??Guid.Empty));
            Reject(()=>Preview("plain"),"credential required");
            catalog.Bind(id,catalog.List().Single(x=>x.Id==id).Revision,Guid.NewGuid());
            if (wire.Count==0)
            {
                var first=Preview("plain");
                Reject(()=>gateway.Start(first.Quote.Request.Id,true),"zero online budget");
                var budget=live.Configure(new(Guid.Empty,"CNY",null,1,1,0,0));
                var second=Preview("plain");
                Reject(()=>gateway.Start(second.Quote.Request.Id,true),"test budget separately required");
                live.Configure(budget with {TestLimit=0.009m});
                check(wire.Count==0 && demo.Current().Today.Held==0,"no spend during preview");
            }
            foreach(string mode in new[]{"plain","stream","json"})
            {
                wire.Mode=mode;
                var plan=Preview(mode);
                check(plan.Messages.Length==1 && !plan.Messages[0].Content.Contains("private"),"fixed test input "+mode);
                int before=wire.Count;
                Reject(()=>gateway.Start(plan.Quote.Request.Id,false),"online consent required");
                gateway.Start(plan.Quote.Request.Id,true);
                await gateway.WaitAsync();
                check(wire.Count==before+1 && gateway.Read() is {Turn.State:"completed", BillingState:"settled",Amount:>0},
                    preset.Name+" offline adapter "+mode);
                Reject(()=>gateway.Start(plan.Quote.Request.Id,true),"single use approval");
            }
        }
        check(wire.RequestsValid && wire.Count==6,"two offline protocols, six requests");
        check(demo.Capture().Entries.Length==0 && live.Capture().Entries.Length==6,"separate online ledger");
        Reject(()=>live.Merge(demo.Capture()),"no cross-ledger restore");
        var provider=catalog.List().Single(x=>x.Spec.Address==wire.Address);
        TrialPreview Next()=>gateway.Preview(new(Guid.Empty,"actor",new(provider.Id,"deepseek-flash"),"test","",
            wire.Mode=="chat"?"ok":"plain",false,gateway.Read().Turn!.Id));
        wire.Mode="chat";
        var chat=Next();
        check(chat.Messages.Length==2,"probe excluded from conversation");
        gateway.Start(chat.Quote.Request.Id,true);
        await gateway.WaitAsync();
        check(wire.RequestsValid && gateway.Read().Turn?.State=="completed","real transport chat with fake response");
        wire.Thinking=true;
        var reasoning=gateway.Preview(new(Guid.Empty,"actor",new(provider.Id,model.ModelId),"test","","ok",false,
            gateway.Read().Turn!.Id,Thinking:true));
        gateway.Start(reasoning.Quote.Request.Id,true);
        await gateway.WaitAsync();
        check(wire.RequestsValid && gateway.Read() is {Turn.State:"draft",Turn.Reply:"",Turn.Usage.Reasoning:512,
            BillingState:"settled",Amount:0.005441m} && gateway.Read().Turn!.Notice.Contains("长度限制"),
            "reasoning exhausts limit without double billing");
        wire.Thinking=false;
        var settings=live.Capture().Budget;
        live.Configure(settings with {TestLimit=1});
        wire.Mode="length";
        gateway.Start(Next().Quote.Request.Id,true);
        await gateway.WaitAsync();
        check(gateway.Read() is {Turn.State:"draft",Turn.Reply:"OK",BillingState:"settled",Amount:>0},
            "truncated output keeps draft and settles returned usage");
        foreach (string mode in new[]{"redirect","missing","leak","timeout"})
        {
            wire.Mode=mode;
            int before=wire.Count;
            var plan=Next();
            gateway.Start(plan.Quote.Request.Id,true);
            await gateway.WaitAsync();
            var view=gateway.Read();
            check(wire.Count==before+1 && view.Amount==null && view.BillingState=="pending" &&
                !JsonSerializer.Serialize(view).Contains(secret) &&
                (view.Turn!.State=="completed")== (mode=="missing"),"online "+mode+" no retry");
        }
        live.Configure(live.Capture().Budget with {TestLimit=0.001m});
        var limited=Next();
        Reject(()=>gateway.Start(limited.Quote.Request.Id,true),"cumulative TP-03 cap");
        live.Configure(live.Capture().Budget with {TestLimit=1});
        var stale=Next();
        catalog.Bind(provider.Id,provider.Revision,Guid.NewGuid());
        Reject(()=>gateway.Start(stale.Quote.Request.Id,true),"changed credentials invalidate preview");
        check(!JsonSerializer.Serialize(live.Report()).Contains(secret),"no key in online report");
    }
}

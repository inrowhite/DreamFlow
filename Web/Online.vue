<script setup lang="ts">
import { computed, ref, onMounted, onUnmounted, watch } from 'vue'
import { api, changes, connected } from './service'
import Billing from './Billing.vue'

type Model={modelId:string,output:number,pricing:string,streaming:boolean,structured:boolean}
type Provider={id:string,revision:string,configured:boolean,spec:{name:string,address:string,models:Model[]}}
type Quote={providerRevision:string,service:string,request:{id:string,provider:string,model:string,test:string|null,input:number,output:number},
  estimate:number,needsConfirmation:boolean,price:{accounting:string,kind:string}}
type Entry={day:string,outcome:string,state:string,tokens:{manual:boolean}|null,details:{quote:Quote,started:string}}
type Preview={messages:{role:string,content:string}[],quote:Quote,address:string,json:boolean,input:{stream:boolean},omitted:number}
type State={sequence:number,turn:{id:string,state:string,usage:{output:number,reasoning:number|null}|null,reply:string,text:string,notice:string,test:string|null}|null,
  billingState:string,amount:number|null,currency:string}
const tab=ref('budget')
const options=ref<{provider:Provider,model:Model}[]>([])
const selected=ref(-1)
const active=computed(()=>options.value[selected.value])
const agents=ref<{revision:string,items:{name:string,id:string,output:number}[]}>()
const actor=ref('actor')
const stream=ref(false)
const thinking=ref(false)
const flash=computed(()=>active.value?.provider.spec.address==='https://api.deepseek.com' && active.value.model.modelId==='deepseek-flash')
const agentLimit=computed(()=>agents.value?.items.find(a=>a.id===actor.value)?.output)
watch(selected,()=>{thinking.value=false})
const question=ref('')
const extra=ref('')
const mode=ref('plain')
const tests=[{id:'plain',label:'普通文本'},{id:'stream',label:'流式输出'},{id:'json',label:'结构化 JSON'}]
const currentMode=computed(()=>tab.value==='chat'?'ok':mode.value)
const state=ref<State>()
const turn=computed(()=>state.value?.turn)
const running=computed(()=>['reserved','running'].includes(turn.value?.state??''))
const records=ref<Entry[]>([])
const preview=ref<Preview>()
const busy=ref(false)
const error=ref('')
const warning=ref('')
const report=computed(()=>tests.map(t=>{
  const row=records.value.find(r=>{
    const q=r.details.quote
    return q.request.test===t.id && q.request.provider===active.value?.provider.id &&
      q.providerRevision===active.value?.provider.revision && q.request.model===active.value?.model.modelId
  })
  const ok=row?.outcome==='成功'
  const usage=!!row?.tokens && !row.tokens.manual
  return {...t,date:row?.day,ok:ok&&usage,result:!row?'未验证':ok?'回复通过':row.outcome,
    usage:!row?'—':usage?'已返回':'未返回'}
}))
const matched=computed(()=>report.value.filter(t=>t.ok).length)
function cost(amount:number,currency:string) {
  return currency+' '+amount.toLocaleString('zh-CN',{maximumFractionDigits:14,minimumFractionDigits:2})
}
function invalidate(){preview.value=undefined; error.value=''; warning.value=''}
watch([selected,mode,actor,stream,thinking,question,extra,tab],invalidate,{flush:'sync'})
function accept(next:State){
  if (!state.value || next.sequence>=state.value.sequence) state.value=next
}
async function update(){
  try {
    accept(await api('online/trial'))
    if(!running.value) records.value=(await api('online/billing')).entries
  } catch { error.value='在线任务状态未知，请先刷新核对，勿重复发送。' }
}
async function run(task:()=>Promise<void>){
  if(busy.value) return
  busy.value=true
  error.value=''
  try { await task() } catch(e){error.value=e instanceof Error?e.message:'操作未完成，请先核对在线流水。'}
  finally {busy.value=false}
}
function load(){
  invalidate()
  void run(async()=>{
    const providers:Provider[]=await api('providers')
    const last=active.value
    options.value=providers.flatMap(provider=>provider.spec.models.map(model=>({provider,model})))
    selected.value=options.value.findIndex(x=>x.provider.id===last?.provider.id && x.model.modelId===last.model.modelId)
    agents.value=await api('agents')
    await update()
  })
}
function prepare(){
  invalidate()
  void run(async()=>{
    const {provider,model}=active.value
    const p:Preview=await api('online/trial/preview',{revision:agents.value!.revision,agentId:actor.value,
      target:{provider:provider.id,model:model.modelId},text:tab.value==='chat'?question.value:'',extra:tab.value==='chat'?extra.value:'',
      scenario:currentMode.value,thinking:tab.value==='chat'&&flash.value&&thinking.value,stream:stream.value,previous:turn.value?.id??'00000000-0000-0000-0000-000000000000'})
    if(p.quote.providerRevision!==provider.revision) throw new Error('供应商已变更，请刷新核对。')
    preview.value=p
  })
}
function send(){
  const p=preview.value!
  invalidate()
  void run(async()=>{
    try {
      accept(await api('online/trial/start',{id:p.quote.request.id,confirmed:true}))
      if (tab.value==='chat') { question.value=''; extra.value='' }
    } finally { await update() }
  })
}
function command(action:string){
  invalidate()
  void run(async()=>{accept(await api('online/trial/'+action,{id:turn.value?.id}));await update()})
}
function change(page:string){ tab.value=page; if(page!=='budget') load() }
onMounted(()=>{changes.on('onlineTrial',update);load()})
onUnmounted(()=>changes.off('onlineTrial',update))
watch(connected,ok=>{invalidate();if(ok)load()})
</script>

<template>
  <section class="online">
    <h2>在线调用 <small>可能产生费用</small></h2>
    <p>默认额度为零。请先核对模型价格与预算。每次只发送预览中的请求，停止后仍可能计费。</p>
    <div class="row">
      <button :disabled="busy" :aria-pressed="tab==='budget'" @click="change('budget')">在线预算与流水</button>
      <button data-test-page :disabled="busy" :aria-pressed="tab==='test'" @click="change('test')">TP-03 兼容性</button>
      <button data-chat-page :disabled="busy" :aria-pressed="tab==='chat'" @click="change('chat')">在线试聊</button>
    </div>
    <p v-if="error" role="alert">{{error}}</p>
    <article v-if="turn && state" data-online-result>
      <div class="row"><b>{{turn.test?'TP-03 · '+turn.test:'在线试聊'}} · {{running?'进行中':turn.state==='completed'?'完成':'保留草稿'}}</b>
        <button v-if="running" @click="command('stop')">停止</button>
        <button v-else @click="command('clear')">清空在线试聊</button>
      </div>
      <p class="copy">{{turn.text}}</p>
      <div class="copy">{{turn.reply}}</div>
      <p v-if="turn.usage">输出 {{turn.usage.output}} Token<span v-if="turn.usage.reasoning!=null">，其中推理 {{turn.usage.reasoning}} Token</span></p>
      <p>{{turn.notice}} {{state.amount!==null?'已结算 '+cost(state.amount,state.currency):state.billingState==='released'?'已释放预留':'用量待核对，保留预留'}}</p>
    </article>
    <Billing v-if="tab==='budget'" online/>
    <fieldset v-else :disabled="busy||!connected||running">
      <div class="row">
        <select data-live-target v-model="selected" aria-label="接收服务与模型">
          <option :value="-1">请选择供应商和模型</option>
          <option v-for="(o,i) in options" :key="i" :value="i">{{o.provider.spec.name}} · {{o.model.modelId}}</option>
        </select>
        <button @click="load">刷新</button>
      </div>
      <p v-if="!options.length">请先在「模型供应商」添加模型、密钥与价格。</p>
      <template v-if="active">
        <p>{{active.provider.spec.address}} · {{active.provider.configured?'本机已配置凭据':'请先设置密钥'}}</p>
        <p v-if="active.model.pricing==='unknown'" role="alert">价格未知，请先核对并配置价格或保守上限。</p>
        <template v-if="tab==='test'">
          <h3>{{matched===3?'三项均通过':matched?'部分通过':'尚未通过'}} · 当前模型与配置</h3>
          <p>只发送固定短文本，不读取作品或历史。点击每一项后单独预览、确认。每项最多输出 256 Token。</p>
          <div class="tests">
            <button v-for="t in report" :key="t.id" :aria-pressed="mode===t.id" @click="mode=t.id">
              <b>{{t.label}}</b><span>{{t.result}} · 用量{{t.usage}}</span><span>{{t.date||'未测试'}}</span>
            </button>
          </div>
          <p>展示当前配置最近一次记录。变更配置后需重新验证。手动补录不算服务返回用量。</p>
        </template>
        <template v-else>
          <label>Agent<select v-model="actor"><option v-for="a in agents?.items" :key="a.id" :value="a.id">{{a.name}}</option></select></label>
          <p>Agent 单次输出上限 {{agentLimit}} Token · 模型上限 {{active.model.output}} Token。可在「Agent 与试聊」调整单次上限。</p>
          <label v-if="flash"><input data-thinking type="checkbox" v-model="thinking">开启 DeepSeek 思考（推理和正文共用输出额度）</label>
          <textarea data-chat-question rows="4" v-model="question" maxlength="6000" placeholder="仅填写允许发往该服务的文字"></textarea>
          <textarea rows="2" v-model="extra" maxlength="2000" placeholder="本次参考文字（模板使用 selected_text 时填写）"></textarea>
          <label><input type="checkbox" v-model="stream">流式回复</label>
          <p>模板和历史按 Agent 设置展开。请先核对每条内容的外发权限，不要填写密钥或仅本地资料。</p>
        </template>
        <button data-live-preview @click="prepare" :disabled="!active.provider.configured||active.model.pricing==='unknown'||(tab==='chat'&&!question.trim())">预览在线请求</button>
        <article v-if="preview">
          <b>{{preview.quote.service}} · {{preview.quote.request.model}}</b>
          <p v-if="flash&&tab==='chat'">思考模式已{{thinking?'开启':'关闭'}}</p>
          <p>{{preview.address}}/chat/completions · {{preview.input.stream?'流式':'普通'}} · {{preview.json?'JSON':'文本'}}</p>
          <div v-for="(line,i) in preview.messages" :key="i" class="copy">{{line.role}} · {{line.content}}</div>
          <p>预估输入 {{preview.quote.request.input}}，最多输出 {{preview.quote.request.output}} Token · 预留 {{cost(preview.quote.estimate,preview.quote.price.accounting)}}</p>
          <p v-if="preview.quote.needsConfirmation" role="alert">超过单次提醒阈值，确认不能突破硬预算。</p>
          <div class="row">
            <button class="pay" data-live-send @click="send">确认在线发送一次</button>
            <button @click="invalidate">取消</button>
          </div>
        </article>
      </template>
    </fieldset>
  </section>
</template>

<style scoped>
.online { max-width:880px; min-width:0; overflow-wrap:anywhere; padding:12px 0 36px }
.row { display:flex; gap:10px; align-items:center; flex-wrap:wrap }
small { color:#fbc884; font-size:13px }
fieldset { padding:0; border:0; margin:20px 0; min-width:0 }
button,select,textarea { padding:10px; border:1px solid #454b60; border-radius:6px; color:inherit; font:inherit; min-width:0 }
select,textarea { background:#11141d; max-width:100% }
textarea { width:100% }
button[aria-pressed=true] { background:#33294d; border-color:#b398ff }
article { background:#1a1e29; border:1px solid #373d50; border-radius:10px; padding:17px; margin:14px 0 }
.tests { display:grid; grid-template-columns:repeat(auto-fit,minmax(170px,1fr)); gap:12px }
.tests button { display:grid; text-align:left; gap:6px }
.tests span { color:#cbd0e1; font-size:13px }
.copy { white-space:pre-wrap; user-select:text; margin:10px 0 }
button:disabled { opacity:.5 }
.pay { background:#ffcf96; color:#17111f; font-weight:bold }
</style>

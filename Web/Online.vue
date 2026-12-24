<script setup lang="ts">
import { computed, ref, onMounted, onUnmounted, watch } from 'vue'
import { api, changes, connected } from './service'
import Billing from './Billing.vue'
import type { DraftLink } from './creation'
import QuoteBudget from './QuoteBudget.vue'
import { budgetBlock, modelIssue, money, trialIssue, type Meter, type Model, type Provider, type Quote,
  type Report, type SettingsSection } from './modelSettings'
import { verification, pollWhileRunning } from './verification'
import './modelSettings.css'

const emit=defineEmits<{navigate:[section:SettingsSection],resume:[link:DraftLink]}>()
type Preview={messages:{role:string,content:string}[],quote:Quote,address:string,json:boolean,input:{stream:boolean},omitted:number}
type State={sequence:number,turn:{id:string,state:string,stream:boolean|null,thinking:boolean|null,target:{model:string},usage:Meter|null,reply:string,text:string,notice:string,test:string|null}|null,
  billingState:string,amount:number|null,currency:string}
const tab=ref('budget')
const options=ref<{provider:Provider,model:Model}[]>([])
const selected=ref(-1)
const active=computed(()=>options.value[selected.value])
const agents=ref<{revision:string,items:{name:string,id:string,context:number,output:number,json:boolean}[]}>()
const actor=ref('actor')
const stream=ref(false)
const thinking=ref(false)
const policy=computed(()=>active.value?.provider.thinkingModes[active.value.model.modelId]??'default')
const thinkingLabel=computed(()=>policy.value==='level'?'增强思考（不勾选为低强度，勾选为高强度）':
  policy.value==='default'?'使用服务默认思考设置（未确认可调）':'开启思考（推理和正文共用输出额度）')
const agent=computed(()=>agents.value?.items.find(a=>a.id===actor.value))
watch([selected,policy],()=>{thinking.value=false})
const question=ref('')
const extra=ref('')
const mode=ref('plain')

const currentMode=computed(()=>tab.value==='chat'?'ok':mode.value)
const state=ref<State>()
const turn=computed(()=>state.value?.turn)
const running=computed(()=>['reserved','running'].includes(turn.value?.state??''))
const ledger=ref<Report>()
const lastQuote=computed(()=>ledger.value?.entries.find(r=>r.id===turn.value?.id)?.details.quote)
const preview=ref<Preview>()
const previewPanel=ref<HTMLElement>()
watch(preview,p=>{if(p)previewPanel.value?.focus()},{flush:'post'})
const busy=ref(false)
const error=ref('')
const report=computed(()=>verification(ledger.value?.entries??[],active.value?.provider,active.value?.model.modelId))
const issue=computed(()=>{
  if(!active.value)return '请先选择供应商和模型。'
  const {provider,model}=active.value
  if(!provider.configured)return '未配置凭据，请在「模型供应商」为该地址设置密钥。'
  const price=modelIssue(model,ledger.value?.budget)
  if(price)return price
  if(tab.value==='test')return model.context<64+Math.min(256,model.output)?'模型上下文不足。请核对 64 个输入 Token 和测试输出预留。':''
  return agent.value?trialIssue(model,agent.value,stream.value):'请先选择 Agent。'
})
const blocked=computed(()=>ledger.value&&preview.value?budgetBlock(ledger.value,preview.value.quote):'')
pollWhileRunning(running,update)
const matched=computed(()=>report.value.filter(t=>t.ok).length)
let generation=0
function invalidate(){generation++;preview.value=undefined; error.value=''}
watch([selected,mode,actor,stream,thinking,question,extra,tab],invalidate,{flush:'sync'})
function accept(next:State){
  if (!state.value || next.sequence>=state.value.sequence) state.value=next
}
async function update(){
  try {
    accept(await api('online/trial'))
    if(!running.value)ledger.value=await api('online/billing')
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
  if(busy.value||running.value||issue.value||tab.value==='chat'&&!question.value.trim())return
  invalidate()
  const request=generation
  void run(async()=>{
    const {provider,model}=active.value
    const p:Preview=await api('online/trial/preview',{revision:agents.value!.revision,agentId:actor.value,
      target:{provider:provider.id,model:model.modelId},text:tab.value==='chat'?question.value:'',extra:tab.value==='chat'?extra.value:'',
      scenario:currentMode.value,thinking:tab.value==='chat'&&policy.value!=='default'&&thinking.value,stream:stream.value,previous:turn.value?.id??'00000000-0000-0000-0000-000000000000'})
    const latest=await api('online/billing')
    if(request!==generation)return
    if(p.quote.providerRevision!==provider.revision) throw new Error('供应商已变更，请刷新核对。')
    ledger.value=latest
    preview.value=p
  })
}
function send(){
  const p=preview.value
  if(!p||busy.value||blocked.value||running.value||!connected.value)return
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
  <section class="online model-settings">
    <div class="row">
      <h2>在线调用</h2><b class="risk">真实服务 · 可能计费</b>
      <button class="link end" @click="emit('navigate','agents')" :disabled="busy">改用本地试聊</button>
    </div>
    <p>先核对供应商，再设置日、月额度，最后选择在线试聊或兼容性测试。每次发送均需确认，停止后仍可能计费。</p>
    <div class="row">
      <button class="link" :disabled="busy" @click="emit('navigate','models')">模型供应商</button>
      <button :disabled="busy" :aria-pressed="tab==='budget'" @click="change('budget')">在线预算与流水</button>
      <button data-chat-page :disabled="busy" :aria-pressed="tab==='chat'" @click="change('chat')">在线试聊</button>
      <button data-test-page :disabled="busy" :aria-pressed="tab==='test'" @click="change('test')">TP-03 兼容性</button>
    </div>
    <p v-if="error" class="status" role="alert">{{error}}</p>
    <article v-if="turn && state" class="panel" data-online-result>
      <div class="row"><b>{{turn.test?'TP-03 · '+turn.test:'在线试聊'}} · {{running?'进行中':turn.state==='completed'?'完成':'保留草稿'}}</b>
        <button v-if="running" :disabled="busy||!connected" @click="command('stop')">停止</button>
        <button v-else :disabled="busy||!connected" @click="command('clear')">清空在线试聊</button>
      </div>
      <p>{{lastQuote?.service??'在线服务'}} · {{turn.target.model}}<span v-if="turn.stream!=null"> · {{turn.stream?'流式':'普通'}}</span><span v-if="turn.thinking!=null"> · {{turn.thinking?'已勾选思考选项':'未勾选思考选项'}}</span></p>
      <p class="copy">{{turn.text}}</p>
      <div class="copy">{{turn.reply}}</div>
      <p v-if="turn.usage">输入 {{turn.usage.input}} · 输出 {{turn.usage.output}} Token<span v-if="turn.usage.reasoning!=null">，其中推理 {{turn.usage.reasoning}} Token</span></p>
      <p>{{turn.notice}} <span v-if="lastQuote">预估 {{money(lastQuote.estimate,lastQuote.price.accounting)}} · </span>
        {{state.amount!==null?'按用量已结算 '+money(state.amount,state.currency):state.billingState==='released'?'已释放预留':running?'等待结算':'用量待核对，保留预留，不自动重发'}}</p>
    </article>
    <Billing v-if="tab==='budget'" online @resume="emit('resume',$event)"/>
    <fieldset v-else class="group stack" :disabled="busy||!connected||running">
      <div class="row">
        <select data-live-target v-model="selected" aria-label="接收服务与模型">
          <option :value="-1">请选择供应商和模型</option>
          <option v-for="(o,i) in options" :key="i" :value="i">{{o.provider.spec.name}} · {{o.model.modelId}}</option>
        </select>
        <button @click="load">刷新</button>
      </div>
      <p v-if="!options.length">{{busy?'正在读取本机配置…':'请先在「模型供应商」添加模型、密钥与价格。'}}</p>
      <p v-if="ledger&&(!ledger.budget.daily||!ledger.budget.monthly)" class="risk">在线{{!ledger.budget.daily?'每日':'每月'}}硬预算为零。仍可在本机预览，请先保存非零日、月额度再发送。</p>
      <p v-if="ledger&&tab==='test'&&!ledger.budget.testLimit" class="risk">TP-03 每家累计上限为零，不能发送测试。</p>
      <template v-if="active">
        <p>接收地址 {{active.provider.spec.address}} · {{active.provider.configured?'本机已配置凭据':'未配置凭据'}}</p>
        <template v-if="tab==='test'">
          <h3>{{matched===3?'三项均通过':matched?'部分通过':'尚未通过'}} · 当前模型与配置</h3>
          <p>只发送固定短文本，不读取作品或历史。点击每一项后单独预览、确认。每项最多输出 {{Math.min(256,active.model.output)}} Token。</p>
          <div class="tests">
            <button v-for="t in report" :key="t.id" :aria-pressed="mode===t.id" @click="mode=t.id">
              <b>{{t.label}}</b><span>{{t.result}} · 用量{{t.usage}}</span><span>{{t.date||'未测试'}}</span>
            </button>
          </div>
          <p>展示当前配置最近一次记录。变更配置后需重新验证。手动补录不算服务返回用量。</p>
        </template>
        <template v-else>
          <label>Agent<select v-model="actor"><option v-for="a in agents?.items" :key="a.id" :value="a.id">{{a.name}}</option></select></label>
          <p>Agent 单次输出上限 {{agent?.output}} Token · 模型上限 {{active.model.output}} Token · 可用上下文 {{Math.min(agent?.context??active.model.context,active.model.context)}} Token。可在「Agent 与试聊」调整单次上限。</p>
          <label><input data-thinking type="checkbox" :disabled="policy==='default'" v-model="thinking">{{thinkingLabel}}</label>
          <label>在线试聊输入<textarea data-chat-question rows="4" v-model="question" maxlength="6000" placeholder="仅填写允许发往该服务的文字"></textarea></label>
          <label>本次参考文字<textarea rows="2" v-model="extra" maxlength="2000" placeholder="模板使用 selected_text 时填写"></textarea></label>
          <label><input type="checkbox" v-model="stream">流式回复</label>
          <p>模板和历史按 Agent 设置展开。请先核对每条内容的外发权限，不要填写密钥或仅本地资料。</p>
        </template>
        <p v-if="issue" role="alert">{{issue}}</p>
        <div class="row"><button data-live-preview :class="{primary:!preview}" @click="prepare" :disabled="!!issue||(tab==='chat'&&!question.trim())">预览在线请求</button></div>
        <article v-if="preview&&ledger" ref="previewPanel" tabindex="-1" class="panel">
          <b>{{tab==='chat'?'在线试聊':'TP-03 测试'}} · {{preview.quote.service}} · {{preview.quote.request.model}}</b>
          <p>供应商配置版本 {{preview.quote.providerRevision}} · 省略历史 {{preview.omitted}} 轮</p>
          <p v-if="tab==='chat'">{{policy==='default'?'思考模式由服务决定':policy==='level'?'思考强度为'+(thinking?'高':'低'):'思考模式已'+(thinking?'开启':'关闭')}}</p>
          <p>{{preview.address}}/chat/completions · {{preview.input.stream?'流式':'普通'}} · {{preview.json?'JSON':'文本'}}</p>
          <div v-for="(line,i) in preview.messages" :key="i" class="copy">{{line.role}} · {{line.content}}</div>
          <QuoteBudget online :quote="preview.quote" :report="ledger" :blocked="blocked">
            <div class="row">
              <button class="primary" data-live-send :disabled="!!blocked" @click="send">确认在线发送一次</button>
              <button @click="invalidate">取消</button>
            </div>
          </QuoteBudget>
        </article>
      </template>
    </fieldset>
  </section>
</template>

<style scoped>
.online>.group { margin-top:16px }
.tests { display:grid; grid-template-columns:repeat(auto-fit,minmax(min(170px,100%),1fr)); gap:12px }
.tests button { display:grid; text-align:left; gap:6px; justify-content:start; padding-block:12px }
.tests span { color:var(--secondary); font-size:13px }
</style>

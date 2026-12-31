<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { LockKeyhole, RefreshCw } from '@lucide/vue'
import { purposes, type Purpose, type DraftLink } from './creation'
import { api, connected } from './service'
import QuoteBudget from './QuoteBudget.vue'
import { budgetBlock, budgetIssue, modelIssue, money, pricing, sample, tokenIssue,
  type Budget, type Entry, type Meter, type Model, type Provider, type Quote, type Report, type SettingsSection } from './modelSettings'
import './modelSettings.css'

const props=defineProps<{online?:boolean}>()
const emit=defineEmits<{navigate:[section:SettingsSection],resume:[link:DraftLink]}>()
const links=ref(new Map<string,DraftLink>())
function source(r:Entry){
  const origin=r.details.origin
  if(!origin || !Object.hasOwn(purposes,origin.owner.purpose))return
  const link=links.value.get(origin.taskId)
  if(link && link.id===origin.owner.objectId)return link
}
const url=props.online?'online/billing':'billing'
function usageLabel(r:Entry){
  const owner=r.details.origin?.owner
  if(owner?.purpose==='Life')return (props.online?'在线':'模拟')+
    (owner.agentId==='director'?' · 作息候选':' · 生活发言')+' · 分支 '+(owner.objectId?.slice(0,6)??'')
  if(owner?.purpose==='OnlineGroup' || owner?.purpose==='LocalGroup')
    return (owner.purpose==='OnlineGroup'?'在线':'模拟')+' · 群聊 '+(owner.objectId?.slice(0,6)??'')+
      (owner.objectRevision?' · 轮次 '+owner.objectRevision.slice(0,6):'')
  if(r.details.origin?.owner.purpose==='OnlineChat')return '在线 · 人物私聊'
  if(r.details.origin?.owner.purpose==='LocalChat')return '模拟 · 人物私聊'
  if(r.details.origin?.owner.purpose==='CharacterTrial')return (props.online?'在线':'模拟')+' · 人物临时试聊'
  const purpose=r.details.origin?.owner.purpose as Purpose
  if(Object.hasOwn(purposes,purpose))return (props.online?'在线':'模拟')+' · '+purposes[purpose]
  return props.online?(r.details.quote.request.test?'TP-03 '+r.details.quote.request.test:'在线试聊'):
    (r.details.quote.request.background?'后台模拟':'前台模拟')
}
const empty = '00000000-0000-0000-0000-000000000000'
const report = ref<Report>()
const budget = ref<Budget>()
const changed = computed(()=>JSON.stringify(report.value?.budget)!==JSON.stringify(budget.value))
const options = ref<{provider:string,model:Model,label:string}[]>([])
const selected = ref(0)
const model = computed(()=>options.value[selected.value]?.model??sample)
const input = ref(1000)
const output = ref(512)
const scenario = ref('success')
const background = ref(false)
const quote = ref<Quote>()
const previewPanel = ref<HTMLElement>()
const budgetError = computed(()=>budget.value?budgetIssue(budget.value):'')
const inputError = computed(()=>tokenIssue(model.value,input.value,output.value)||modelIssue(model.value,budget.value))
const blocked = computed(()=>report.value&&quote.value?budgetBlock(report.value,quote.value):'')
watch(quote,q=>{if(q)previewPanel.value?.focus()},{flush:'post'})
const message = ref('')
const error = ref('')
const busy = ref(false)
const pendingOnly = ref(false)
const rows = computed(()=>report.value?.entries.filter(e=>!pendingOnly.value || (e.state!=='settled'&&e.state!=='released')) ?? [])
const current = ref('')
const meter = ref<{input:number|'',output:number|'',cached:Meter['cached']}>({input:'',output:'',cached:null})
const status:Record<string,string> = {settled:'已结算',reserved:'已预留',pending:'未结算',released:'已释放',sent:'已发出'}
const periods = computed(()=>report.value ? [
  {name:'今日',amount:report.value.today,limit:report.value.budget.daily},
  {name:'本月',amount:report.value.month,limit:report.value.budget.monthly}
] : [])
function format(n:number, currency=report.value?.budget.currency) {
  return money(n,currency!)
}
let generation=0
function clear() { generation++; quote.value=undefined; error.value=message.value='' }
watch([input,output,selected,scenario,background,budget],clear,{deep:true,flush:'sync'})
async function run(action:()=>Promise<void>) {
  if (busy.value) return
  busy.value=true
  error.value=message.value=''
  try { await action() }
  catch(e) { error.value=e instanceof Error ? e.message : '请刷新后核对流水。' }
  finally { busy.value=false }
}
async function refresh() {
  clear()
  const providers:Provider[] = props.online?[]:await api('providers')
  options.value=[{provider:empty,model:sample,label:'本地示例 · demo'},...providers.flatMap(p=>p.spec.models.map(m=>({
    provider:p.id,model:m,label:p.spec.name+' · '+m.modelId
  })))]
  selected.value=0
  report.value=await api(url)
  budget.value={...report.value!.budget}
  current.value=''
  links.value.clear()
  if(report.value!.entries.some(r=>Object.hasOwn(purposes,r.details.origin?.owner.purpose??''))){
    const drafts:DraftLink[]=await api('creation/links')
    links.value=new Map(drafts.map(d=>[d.taskId,d]))
  }
}
function save() {
  if(!changed.value||budgetError.value)return
  void run(async()=>{
    await api(url+'/settings',budget.value)
    await refresh()
    message.value=props.online?'已保存在线预算。':'已保存模拟预算。'
  })
}
function preview() {
  if(changed.value||inputError.value||busy.value)return
  clear()
  const request=generation
  void run(async()=>{
    const {provider,model}=options.value[selected.value]
    const q:Quote=await api('billing/preview',{id:empty,provider,model:model.modelId,input:input.value,output:output.value,background:background.value})
    const latest:Report=await api(url)
    if(request!==generation)return
    if(latest.budget.revision!==budget.value!.revision)throw new Error('预算已变化，请刷新后重新预估。')
    report.value=latest
    quote.value=q
  })
}
function submit() {
  const q=quote.value
  if(!q||busy.value||blocked.value||!connected.value)return
  quote.value=undefined
  void run(async()=>{
    report.value=await api('billing/simulate',{id:q.request.id,confirmed:q.needsConfirmation,scenario:scenario.value})
    message.value='已记录本次模拟，请在下方核对。'
    pendingOnly.value=false
  })
}
function reconcile(row:Entry) {
  if(meter.value.input===''||meter.value.output==='')return
  clear()
  void run(async()=>{
    report.value=await api(url+'/reconcile',{id:row.id,usage:meter.value})
    current.value=''
    message.value=props.online?'已按原计费日期和价格快照结算。':'已按原计费日期和价格快照模拟结算，不扣费。'
  })
}
onMounted(()=>void run(refresh))
watch(connected,ok=>{ clear(); if(ok && !changed.value) void run(refresh) })
</script>

<template>
  <section class="ledger model-settings">
    <div class="row"><h2>{{online?'在线':'模拟'}}用量与预算</h2>
      <b :class="online?'risk':'local'">{{online?'真实服务 · 可能计费':'本地示例 · 不扣费'}}</b>
      <button class="end" :disabled="busy || !connected" @click="run(refresh)"><RefreshCw/>{{changed?'放弃修改并刷新':'刷新'}}</button>
    </div>
    <p v-if="report">本机日期 {{report.day}} · {{report.budget.currency}} · {{online?'按估价控制发送，最终金额以供应商账单为准。':'模拟用量单独记账，不联网，也不授权在线调用。'}}</p>
    <div class="row" v-if="!online">
      <button class="link" :disabled="changed||busy" @click="emit('navigate','agents')">去本地试聊</button>
      <button class="link" :disabled="changed||busy" @click="emit('navigate','online')">查看在线账本</button>
    </div>
    <div class="status" v-if="error || message">
      <div v-if="error" role="alert">{{error}}</div><div v-else role="status">{{message}}</div>
    </div>
    <p v-else-if="busy&&!report" role="status">正在读取{{online?'在线':'模拟'}}账本…</p>
    <fieldset v-if="report && budget" :disabled="busy || !connected">
      <p role="alert" v-if="report.incomplete">历史用量不完整或存在冲突，请核对流水。{{online?'':'核对前暂停后台模拟。'}}</p>
      <div class="grid">
        <article v-for="p in periods" :key="p.name" class="panel">
          <div class="row"><h3>{{p.name}}{{online?'在线':'模拟'}}用量</h3><span class="end">限额 {{format(p.limit)}}</span></div>
          <p class="row risk limit-closed" v-if="p.limit===0">
            <LockKeyhole aria-hidden="true"/>限额为零，已关闭新增{{online?'在线调用':'模拟请求'}}
          </p>
          <template v-else>
            <progress :aria-label="p.name+'预算占用'" :value="Math.min(p.limit,p.amount.used)" :max="p.limit"></progress>
            <b v-if="p.amount.remaining<=0" class="risk">{{p.amount.remaining===0?'额度已用尽':'超出限额 '+format(-p.amount.remaining)}}，暂停新增调用</b>
            <b v-else>剩余 {{format(p.amount.remaining)}}</b>
          </template>
          <p>{{online?'在线':'模拟'}}已结算 {{format(p.amount.settled)}} · 预留 {{format(p.amount.held)}}</p>
          <span>{{p.amount.pending&&!p.amount.tokens?'用量待核对':'已知 '+p.amount.tokens+' Token'}} · 未结算 {{p.amount.pending}} 笔</span>
        </article>
      </div>
      <p v-if="!online">今日后台模拟 {{report.today.background}} 次 · {{report.budget.backgroundLimit?'上限 '+report.budget.backgroundLimit+' 次，发送后取消仍占次数':'后台次数限额为零，仍可手动试算'}}</p>
      <p v-else-if="report.budget.testLimit===0" class="risk">TP-03 测试额度为零，兼容性测试已关闭。该额度不影响在线试聊。</p>
      <form class="group stack" @submit.prevent="save">
        <h3>{{online?'在线':'模拟'}}预算 · {{budget.currency}}</h3>
        <div class="grid">
          <label>每日硬预算<input type="number" data-daily min="0" max="100000000" step="any" required v-model.number="budget.daily"></label>
          <label>每月硬预算<input data-monthly type="number" min="0" max="100000000" step="any" required v-model.number="budget.monthly"></label>
          <label>单次提醒阈值<input data-reminder type="number" min="0" max="100000000" step="any" required v-model.number="budget.reminder"></label>
          <label v-if="online">TP-03 每家累计上限<input data-test-limit type="number" min="0" max="100000000" step="any" required v-model.number="budget.testLimit"></label>
          <label>每日后台次数上限<input data-background-limit type="number" min="0" max="1000000" required v-model.number="budget.backgroundLimit"></label>
        </div>
        <details>
          <summary>记账币种与手动汇率 · {{budget.currency}} · {{budget.cnyPerUsd??'未设置汇率'}}</summary>
          <div class="grid">
            <label>记账币种<select v-model="budget.currency"><option>CNY</option><option>USD</option></select></label>
            <label>手动汇率（1 USD 兑 CNY）<input type="number" min="0.0001" max="10000" step="any" placeholder="跨币种时必填"
              :value="budget.cnyPerUsd" @input="budget.cnyPerUsd=($event.target as HTMLInputElement).value===''?null:Number(($event.target as HTMLInputElement).value)"></label>
          </div>
          <p>本月已有流水或仍有未结算项时不能更换记账币种。</p>
        </details>
        <p v-if="budgetError" role="alert">{{budgetError}}</p>
        <div class="row">
          <p v-if="changed" class="risk">预算尚未保存，保存后可重新预览。{{online?'':'修改模拟预算后需要重新授权自动互动。'}}</p>
          <p v-else>仅超出单次阈值时提醒，确认无法突破硬预算。</p>
          <button class="end primary" data-budget-save :disabled="!changed||!!budgetError">保存预算</button>
        </div>
      </form>
      <form v-if="!online" class="group stack" @submit.prevent="preview">
        <div class="row"><h3>模拟一次调用</h3><b class="local">本地示例 · 不扣费</b></div>
        <div class="grid">
          <label>模型<select v-model="selected"><option v-for="(o,i) in options" :key="i" :value="i">{{o.label}}</option></select></label>
          <label>模拟结果<select data-scenario v-model="scenario">
            <option value="success">成功，返回用量</option><option value="timeout">超时，结果不明</option>
            <option value="missing">成功，缺少用量</option><option value="failed">失败，返回用量</option>
            <option value="cancel">发送前取消</option><option value="stop">发送后取消</option>
          </select></label>
          <label>预计输入 Token<input data-estimate-input type="number" min="1" :max="Math.max(1,model.context-output)" required v-model.number="input"></label>
          <label>预留最大输出 Token<input data-estimate-output type="number" min="1" :max="model.output" required v-model.number="output"></label>
        </div>
        <p>当前模型上下文共 {{model.context}} Token，输入与输出合计不能超过此值，输出上限 {{model.output}} Token。</p>
        <p v-if="!selected">示例每百万 Token 输入 ¥10、输出 ¥50、缓存命中 ¥2。返回用量时模拟输出一半，输入四分之一命中缓存。</p>
        <p v-if="inputError" role="alert" data-estimate-error>{{inputError}}</p>
        <div class="row"><label><input type="checkbox" v-model="background">模拟后台请求</label>
          <button data-preview class="end" :class="{primary:!quote}" :disabled="changed||!!inputError">预估费用</button></div>
        <article v-if="quote" ref="previewPanel" data-quote class="panel" tabindex="-1">
          <b>模拟计价 · {{quote.service}} · {{quote.request.model}}</b>
          <QuoteBudget :quote="quote" :report="report" :blocked="blocked">
            <div class="row">
              <button type="button" data-submit class="primary" :disabled="!!blocked" @click="submit">{{quote.needsConfirmation?'确认费用并模拟':'开始模拟'}}</button>
              <button type="button" data-cancel @click="clear">取消</button>
            </div>
          </QuoteBudget>
        </article>
      </form>
      <div class="group row"><h3>{{online?'在线':'模拟'}}调用记录 · {{rows.length}}</h3>
        <label class="end"><input type="checkbox" v-model="pendingOnly">仅未结算</label></div>
      <p v-if="!rows.length">暂无对应流水。</p>
      <article v-for="r in rows" :key="r.id" class="group" data-entry>
        <div class="row">
          <b :class="online?'risk':'local'">{{online?'在线调用':'本地示例 · 不扣费'}}</b>
          <b>{{r.details.quote.service}} · {{r.details.quote.request.model}}</b>
          <span class="tag end">{{r.outcome}} · {{status[r.state]}}</span></div>
        <p>{{new Date(r.details.started).toLocaleString()}} · {{usageLabel(r)}} · {{r.durationMs??'—'}} ms {{r.tokens?.manual?'· 手动核对':''}}</p>
        <b v-if="r.amount!==null">{{online?'按用量已结算':'模拟已结算'}} {{format(r.amount,r.details.quote.price.accounting)}}</b>
        <b v-else-if="r.state==='released'">未发送，已释放预留</b>
        <b v-else class="risk">{{r.state==='pending'?'用量待核对':'等待结算'}} · 保留 {{format(r.details.quote.estimate,r.details.quote.price.accounting)}}，不自动重发</b>
        <p v-if="r.tokens">输入 {{r.tokens.input}} · 输出 {{r.tokens.output}}<span v-if="r.tokens.reasoning!=null">（含推理 {{r.tokens.reasoning}}）</span> · 缓存命中 {{r.tokens.cached??'未知'}} Token</p>
        <details><summary>请求与计价快照</summary>
          <p>{{r.id}} · 计费日 {{r.day}} · {{pricing[r.details.quote.price.kind]}}</p>
          <p v-if="r.details.quote.providerRevision!==empty">供应商配置版本 {{r.details.quote.providerRevision}}</p>
          <p v-if="r.details.origin&&Object.hasOwn(purposes,r.details.origin.owner.purpose)">账本不保存正文。已结束的草稿和已放弃的结果无法从这里打开。</p>
          <p>预估 {{format(r.details.quote.estimate,r.details.quote.price.accounting)}} · {{r.details.quote.price.currency}} / 百万 Token · 输入 {{r.details.quote.price.input}} · 输出 {{r.details.quote.price.output}} · 缓存 {{r.details.quote.price.cache??'按输入'}} · 换算系数 {{r.details.quote.price.rate}}</p>
        </details>
        <button type="button" v-if="source(r)" data-from-ledger :disabled="changed || busy || !connected || !!current"
          @click="emit('resume',source(r)!)">回到{{source(r)?.kind==='world'?'世界':'角色'}}草稿 · 查看本次记录</button>
        <button type="button" v-if="r.state==='pending' && current!==r.id" data-review
          @click="current=r.id;meter={input:online?'':r.details.quote.request.input,output:'',cached:null}">核对用量</button>
        <form v-if="current===r.id" class="panel stack" @submit.prevent="reconcile(r)">
          <b>{{online?'请按供应商记录填写实际用量，未核实请保留未结算状态。':'本地示例 · 不扣费，仅调整模拟流水。'}}</b>
          <div class="grid">
            <label>实际输入 Token<input data-actual-input type="number" min="0" max="100000000" required v-model.number="meter.input"></label>
            <label>实际输出 Token<input data-actual type="number" min="0" max="100000000" required v-model.number="meter.output"></label>
            <label>缓存命中（可选）<input type="number" min="0" :max="meter.input" :value="meter.cached"
              @input="meter.cached=($event.target as HTMLInputElement).value===''?null:Number(($event.target as HTMLInputElement).value)"></label>
          </div>
          <p>输入、输出均为 0 到 100000000 的整数。缓存命中不超过实际输入，未知可留空。</p>
          <div class="row"><button data-settle>确认{{online?'':'模拟'}}结算</button><button type="button" @click="current=''">取消</button></div>
        </form>
      </article>
    </fieldset>
  </section>
</template>

<style scoped>
progress { display:block; width:100%; height:10px; margin:16px 0; accent-color:var(--accent) }
.ledger .limit-closed { margin-block:16px }
.ledger .panel p { margin-bottom:6px }
.ledger .grid:has([data-daily]) { grid-template-columns:repeat(auto-fit,minmax(min(180px,100%),1fr)) }
.ledger .group>.row>p { margin:0 }
</style>

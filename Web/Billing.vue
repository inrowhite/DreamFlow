<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { RefreshCw } from '@lucide/vue'
import { api, connected } from './service'

const props=defineProps<{online?:boolean}>()
const url=props.online?'online/billing':'billing'
type Budget = {revision:string,currency:string,cnyPerUsd:number|null,daily:number,monthly:number,reminder:number,backgroundLimit:number,testLimit:number}
type Totals = {settled:number,held:number,tokens:number,background:number,pending:number,used:number,remaining:number}
type Meter = {input:number,output:number,cached:number|null,manual?:boolean,reasoning?:number|null}
type Target = {provider:string,model:string}
type Quote = {request:Target & {id:string,input:number,output:number,background:boolean,test?:string},service:string,
  price:{accounting:string,currency:string,rate:number,input:number,output:number,cache:number|null,kind:string},
  estimate:number, needsConfirmation:boolean}
type Entry = {id:string,day:string,state:string,outcome:string,tokens:Meter|null,amount:number|null,
  durationMs:number|null,details:{started:string,quote:Quote}}
type Report = {day:string,budget:Budget,today:Totals,month:Totals,entries:Entry[],incomplete:boolean}
type Provider = {id:string,spec:{name:string,models:{modelId:string}[]}}
const empty = '00000000-0000-0000-0000-000000000000'
const report = ref<Report>()
const budget = ref<Budget>()
const changed = computed(()=>JSON.stringify(report.value?.budget)!==JSON.stringify(budget.value))
const options = ref<(Target & {label:string})[]>([])
const selected = ref(0)
const input = ref(1000)
const output = ref(512)
const scenario = ref('success')
const background = ref(false)
const quote = ref<Quote>()
const message = ref('')
const error = ref('')
const busy = ref(false)
const pendingOnly = ref(false)
const rows = computed(()=>report.value?.entries.filter(e=>!pendingOnly.value || e.state==='pending') ?? [])
const current = ref('')
const meter = ref<Meter>({input:0,output:0,cached:null})
const status:Record<string,string> = {settled:'已结算',reserved:'已预留',pending:'未结算',released:'已释放',sent:'已发出'}
const periods = computed(()=>report.value ? [
  {name:'本月',amount:report.value.month,limit:report.value.budget.monthly},
  {name:'今日',amount:report.value.today,limit:report.value.budget.daily}
] : [])
function format(n:number, currency=report.value?.budget.currency) {
  return (currency==='USD'?'$':'¥') + n.toLocaleString('zh-CN',{minimumFractionDigits:2,maximumFractionDigits:16})
}
const pricing:Record<string,string> = {priced:'已知单价',free:'明确零价',ceiling:'按保守上限估算'}
function clear() { quote.value=undefined; error.value=message.value='' }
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
  const providers:Provider[] = await api('providers')
  options.value=[{provider:empty,model:'demo',label:'本地示例 · demo'},...providers.flatMap(p=>p.spec.models.map(m=>({
    provider:p.id,model:m.modelId,label:p.spec.name+' · '+m.modelId
  })))]
  selected.value=0
  report.value=await api(url)
  budget.value={...report.value!.budget}
  current.value=''
}
function save() {
  void run(async()=>{
    await api(url+'/settings',budget.value)
    await refresh()
    message.value=props.online?'已保存在线预算。':'已保存模拟预算。'
  })
}
function preview() {
  void run(async()=>{
    const {provider,model}=options.value[selected.value]
    quote.value=await api('billing/preview',{id:empty,provider,model,input:input.value,output:output.value,background:background.value})
  })
}
function submit() {
  const q=quote.value!
  quote.value=undefined
  void run(async()=>{
    report.value=await api('billing/simulate',{id:q.request.id,confirmed:q.needsConfirmation,scenario:scenario.value})
    message.value='已记录本次模拟，请在下方核对。'
    pendingOnly.value=false
  })
}
function reconcile(row:Entry) {
  void run(async()=>{
    report.value=await api(url+'/reconcile',{id:row.id,usage:meter.value})
    current.value=''
    message.value='已按原计费日期和价格快照结算。'
  })
}
onMounted(()=>void run(refresh))
watch(connected,ok=>{ clear(); if(ok && !changed.value) void run(refresh) })
</script>

<template>
  <section class="ledger">
    <div class="line"><h2>用量与预算</h2><span>{{online?'真实服务':'仅模拟'}}</span>
      <button :disabled="busy || !connected" @click="run(refresh)"><RefreshCw/>{{changed?'放弃修改并刷新':'刷新'}}</button>
    </div>
    <p>按本机日期 {{report?.day}} 统计。{{online?'真实请求可能计费。预算按估价控制发送，最终金额以供应商账单为准。':'仅使用模拟流水，不联网、不扣费，也不授权真实调用。'}}</p>
    <div class="notice" v-if="error || message">
      <div v-if="error" role="alert">{{error}}</div><div v-else role="status">{{message}}</div>
    </div>
    <fieldset v-if="report && budget" :disabled="busy || !connected">
      <p role="alert" v-if="report.incomplete">历史用量不完整或存在冲突，核对前暂停后台模拟。</p>
      <div class="grid">
        <article v-for="p in periods" :key="p.name">
          <div class="line"><b>{{p.name}}已用与预留</b><strong>{{format(p.amount.used)}} / {{format(p.limit)}}</strong></div>
          <progress :aria-label="p.name+'预算占用'" :value="p.limit ? Math.min(1,p.amount.used/p.limit) : 1" max="1"></progress>
          <p>已结算 {{format(p.amount.settled)}} · 预留 {{format(p.amount.held)}}</p>
          <p>已知 {{p.amount.tokens}} Token · 待结算 {{p.amount.pending}} 笔</p>
          <p v-if="p.amount.remaining<=0" role="alert">额度为零或已达硬预算，暂停新增调用。</p>
          <b v-else>剩余 {{format(p.amount.remaining)}}</b>
        </article>
      </div>
      <p v-if="!online">今日后台次数 {{report.today.background}} / {{report.budget.backgroundLimit}} · 发送后取消仍占次数</p>
      <form @submit.prevent="save">
        <div class="line"><h3>{{online?'在线':'模拟'}}预算</h3><button data-budget-save :disabled="!changed">保存预算</button></div>
        <div class="grid">
          <label>每日硬预算<input type="number" data-daily min="0" step="any" required v-model.number="budget.daily"></label>
          <label>每月硬预算<input data-monthly type="number" min="0" step="any" required v-model.number="budget.monthly"></label>
          <label>单次提醒阈值<input data-reminder type="number" min="0" step="any" required v-model.number="budget.reminder"></label>
          <label v-if="online">TP-03 每家累计上限<input data-test-limit type="number" min="0" step="any" required v-model.number="budget.testLimit"></label>
          <label v-else>每日后台次数上限<input type="number" min="0" required v-model.number="budget.backgroundLimit"></label>
          <label>记账币种<select v-model="budget.currency"><option>CNY</option><option>USD</option></select></label>
          <label>手动汇率（1 USD 兑 CNY）<input type="number" min="0.0001" max="10000" step="any" placeholder="跨币种时必填"
            :value="budget.cnyPerUsd" @input="budget.cnyPerUsd=($event.target as HTMLInputElement).value===''?null:Number(($event.target as HTMLInputElement).value)"></label>
        </div>
        <p v-if="changed" role="alert">预算尚未保存，保存后可重新试算。</p>
        <p v-else>仅超出提醒阈值时需确认。确认无法突破硬预算。已有当月流水或未结算项时保留原币种。</p>
      </form>
      <form v-if="!online" @submit.prevent="preview">
        <h3>模拟一次调用</h3>
        <div class="grid">
          <label>模型<select v-model="selected"><option v-for="(o,i) in options" :key="i" :value="i">{{o.label}}</option></select></label>
          <label>模拟结果<select data-scenario v-model="scenario">
            <option value="success">成功，返回用量</option><option value="timeout">超时，结果不明</option>
            <option value="missing">成功，缺少用量</option><option value="failed">失败，返回用量</option>
            <option value="cancel">发送前取消</option><option value="stop">发送后取消</option>
          </select></label>
          <label>预计输入 Token<input type="number" min="1" required v-model.number="input"></label>
          <label>预留最大输出 Token<input type="number" min="1" required v-model.number="output"></label>
        </div>
        <p v-if="!selected">示例每百万 Token 输入 ¥10、输出 ¥50、缓存命中 ¥2。返回用量时模拟输出一半，输入四分之一命中缓存。</p>
        <div class="line"><label class="check"><input type="checkbox" v-model="background">模拟后台请求</label>
          <button data-preview :disabled="changed">预估费用</button></div>
        <article v-if="quote" data-quote>
          <b>{{quote.service}} · {{quote.request.model}} · {{pricing[quote.price.kind]}} · 预计预留 {{format(quote.estimate)}}</b>
          <p>{{quote.request.input}} 输入 + 最多 {{quote.request.output}} 输出 Token · {{quote.price.currency}} → {{quote.price.accounting}} × {{quote.price.rate}}</p>
          <p v-if="quote.needsConfirmation" role="alert">超过单次提醒阈值，请确认费用。取消不会产生流水。</p>
          <div class="line">
            <button type="button" data-submit class="primary" @click="submit">{{quote.needsConfirmation?'确认费用并模拟':'开始模拟'}}</button>
            <button type="button" data-cancel @click="clear">取消</button>
          </div>
        </article>
      </form>
      <div class="line"><h3>{{online?'在线':'模拟'}}调用记录 · {{rows.length}}</h3>
        <label class="check"><input type="checkbox" v-model="pendingOnly">仅未结算</label></div>
      <p v-if="!rows.length">暂无对应流水。</p>
      <article v-for="r in rows" :key="r.id" data-entry>
        <div class="line"><b>{{r.details.quote.service}} · {{r.details.quote.request.model}}</b>
          <span>{{r.outcome}} · {{status[r.state]}}</span></div>
        <p>{{new Date(r.details.started).toLocaleString()}} · {{online?(r.details.quote.request.test?'TP-03 '+r.details.quote.request.test:'在线试聊'):(r.details.quote.request.background?'后台模拟':'前台模拟')}} · {{r.durationMs??'—'}} ms {{r.tokens?.manual?'· 手动核对':''}}</p>
        <b v-if="r.amount!==null">已结算 {{format(r.amount,r.details.quote.price.accounting)}}</b>
        <b v-else-if="r.state==='released'">未发送，已释放预留</b>
        <b v-else>用量待核对 · 保留 {{format(r.details.quote.estimate,r.details.quote.price.accounting)}}，不自动重发</b>
        <p v-if="r.tokens">输入 {{r.tokens.input}} · 输出 {{r.tokens.output}}<span v-if="r.tokens.reasoning!=null">（含推理 {{r.tokens.reasoning}}）</span> · 缓存命中 {{r.tokens.cached??'未知'}} Token</p>
        <details><summary>请求与计价快照</summary>
          <p>{{r.id}} · 计费日 {{r.day}} · {{pricing[r.details.quote.price.kind]}}</p>
          <p>预估 {{format(r.details.quote.estimate,r.details.quote.price.accounting)}} · {{r.details.quote.price.currency}} / 百万 Token · 输入 {{r.details.quote.price.input}} · 输出 {{r.details.quote.price.output}} · 缓存 {{r.details.quote.price.cache??'按输入'}} · 换算系数 {{r.details.quote.price.rate}}</p>
        </details>
        <button type="button" v-if="r.state==='pending' && current!==r.id" data-review
          @click="current=r.id;meter={input:r.details.quote.request.input,output:0,cached:null}">核对用量</button>
        <form v-if="current===r.id" @submit.prevent="reconcile(r)">
          <div class="grid">
            <label>实际输入<input type="number" min="0" required v-model.number="meter.input"></label>
            <label>实际输出<input data-actual type="number" min="0" required v-model.number="meter.output"></label>
            <label>缓存命中（可选）<input type="number" min="0" :max="meter.input" :value="meter.cached"
              @input="meter.cached=($event.target as HTMLInputElement).value===''?null:Number(($event.target as HTMLInputElement).value)"></label>
          </div>
          <div class="line"><button data-settle>确认结算</button><button type="button" @click="current=''">取消</button></div>
        </form>
      </article>
    </fieldset>
  </section>
</template>

<style scoped>
.ledger { min-width:0; max-width:880px; overflow-wrap:anywhere; padding:12px 0 40px }
fieldset { border:0; margin:0; padding:0; min-width:0 }
.line,.check { display:flex; gap:12px; align-items:center; flex-wrap:wrap }
.line button:first-of-type,.line strong { margin-left:auto }
.line span { color:#d0baff; background:#33294d; border-radius:5px; padding:4px 8px }
.grid { display:grid; gap:14px; grid-template-columns:repeat(auto-fit,minmax(min(265px,100%),1fr)) }
article { margin:12px 0; border:1px solid #3d4255; background:#1b1e29; border-radius:10px; padding:16px }
form { border-block:1px solid #303441; padding-bottom:14px }
form+form { border-top:none }
label { display:grid; gap:7px; color:#cbd0e1; min-width:0 }
input,select,button { border:1px solid #444c62; border-radius:6px; padding:9px; font:inherit; min-width:0; color:inherit; accent-color:#b398ff }
select,input { background:#11141d }
button:hover { border-color:#b398ff }
button:disabled { opacity:.48 }
.primary { color:#17111f; background:#b398ff }
progress { width:100%; margin-top:14px; accent-color:#b398ff }
.notice { position:sticky; top:0; padding:12px; color:#a6dfcb; background:#26293c; z-index:1 }
details { margin:12px 0; color:#bcb1e5 }
summary { cursor:pointer }
article form { padding-top:12px }
article form .line { margin-top:12px }
</style>

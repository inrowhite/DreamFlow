<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, watch } from 'vue'
import { Copy, Feather, Play, Square, Plus, RefreshCw } from '@lucide/vue'
import { api, changes, connected } from './service'

type Target={provider:string,model:string}
type Agent={id:string,name:string,role:string,template:string,defaultTarget:Target|null,temperature:number,
  context:number,output:number,json:boolean,useSample:boolean,useHistory:boolean}
type Book={revision:string,items:Agent[],defaultTarget:Target|null}
type Line={role:string,content:string}
type Preview={messages:Line[],address:string,reason:string,target:Target,temperature:number,json:boolean,omitted:number,
  quote:{service:string,estimate:number,needsConfirmation:boolean,request:{id:string,input:number,output:number},price:{accounting:string}}}
type Turn={id:string,agentId:string,text:string,reply:string,state:string,notice:string,started:string}
type View={turn:Turn|null,history:Line[],billingState:string|null,amount:number|null,currency:string|null,sequence:number}
const empty='00000000-0000-0000-0000-000000000000'
const book=ref<Book>()
const item=ref<Agent>()
const targets=ref<{value:Target,label:string}[]>([])
const globalTarget=ref<Target|null>(null)
const target=ref<Target|null>(null)
const previous=ref<View>()
const turn=computed(()=>previous.value?.turn)
const running=computed(()=>['running','reserved'].includes(turn.value?.state??''))
const preset=computed(()=>!!item.value?.id && !/^[0-9a-f]{32}$/.test(item.value.id))
const dirty=computed(()=>JSON.stringify(item.value)!==JSON.stringify(book.value?.items.find(a=>a.id===item.value?.id)))
const globalDirty=computed(()=>JSON.stringify(globalTarget.value)!==JSON.stringify(book.value?.defaultTarget))
const editing=ref(false)
const busy=ref(false)
const error=ref('')
const note=ref('')
const remove=ref(false)
const text=ref('林远问：明日几时动身？')
const extra=ref('')
const stream=ref(true)
const scenario=ref('ok')
const preview=ref<Preview>()
const tried=ref(false)
const variables=['world','characters','user_identity','selected_text']
const roles:Record<string,string>={system:'任务与资料',user:'我',assistant:'模拟回复'}
const states:Record<string,string>={completed:'已完成',draft:'已保留草稿',reserved:'已预留',running:'生成中',received:'已收件'}
const billing:Record<string,string>={reserved:'已预留',pending:'未结算，请到用量与预算核对',released:'已释放',sent:'已发出',settled:'已结算'}
function money(n:number,currency:string|null) { return (currency==='USD'?'$':'¥')+n.toLocaleString('zh-CN',{minimumFractionDigits:2,maximumFractionDigits:14}) }
function invalidate() {
  preview.value=undefined
  error.value=note.value=''
  remove.value=false
}
watch([item,text,extra,stream,target,scenario,globalTarget],invalidate,{deep:true,flush:'sync'})
function select(id:string) {
  const a=book.value!.items.find(x=>x.id===id) ?? book.value!.items[0]
  item.value={...a}
  target.value=null
  extra.value=''
  invalidate()
}
function create(copy:boolean) {
  const a=item.value!
  item.value=copy?{...a,id:'',name:a.name.slice(0,45)+' 副本'}:{
    id:'',name:'',role:'',template:'',defaultTarget:null,temperature:0.7,context:8192,output:512,
    json:false,useSample:false,useHistory:true
  }
  editing.value=true
}
function accept(view:View) {
  if (!previous.value || view.sequence>=previous.value.sequence) previous.value=view
}
async function update() {
  try { accept(await api('trial')) }
  catch { error.value='未能读取任务，请刷新核对，不要重复发送。' }
}
async function run(action:()=>Promise<void>) {
  if (busy.value) return
  busy.value=true
  note.value=error.value=''
  try { await action() }
  catch(e) { error.value=e instanceof Error?e.message:'操作失败，请核对任务状态。' }
  finally { busy.value=false }
}
async function load() {
  const providers:{id:string,spec:{name:string,models:{modelId:string}[]}}[]=await api('providers')
  targets.value=[{value:{provider:empty,model:'demo'},label:'本地示例 · demo'},
    ...providers.flatMap(p=>p.spec.models.map(m=>({value:{provider:p.id,model:m.modelId},label:p.spec.name+' · '+m.modelId})))]
  book.value=await api('agents')
  globalTarget.value=book.value!.defaultTarget
  await update()
  select(item.value?.id||turn.value?.agentId||'actor')
  if (!tried.value && turn.value) text.value=turn.value.state==='completed'?'':turn.value.text
  tried.value=true
}
function save(action:string) {
  void run(async()=>{
    const agent=item.value!
    const next:Book=await api('agents',{revision:book.value!.revision,action,
      item:action==='global'?{...agent,defaultTarget:globalTarget.value}:agent})
    book.value=next
    globalTarget.value=next.defaultTarget
    select(action==='create'?next.items[next.items.length-1].id:agent.id)
    note.value=action==='delete'?'已删除自定义 Agent。':'Agent 设置已保存。'
  })
}
function prepare() {
  void run(async()=>{
    preview.value=await api('trial/preview',{revision:book.value!.revision,agentId:item.value!.id,target:target.value,
      text:text.value,extra:extra.value,scenario:scenario.value,stream:stream.value,previous:turn.value?.id??empty})
  })
}
function start() {
  const p=preview.value!
  preview.value=undefined
  void run(async()=>{
    try {
      accept(await api('trial/start',{id:p.quote.request.id,confirmed:p.quote.needsConfirmation}))
      text.value=extra.value=''
      target.value=null
    } finally { await update() }
  })
}
function command(action:string) {
  void run(async()=>{
    accept(await api('trial/'+action,{id:turn.value?.id??empty}))
    if (action==='clear') { text.value=extra.value=''; invalidate() }
  })
}
import { pollWhileRunning } from './verification'
pollWhileRunning(running,update)
onMounted(()=>{changes.on('trial',update);void run(load)})
onUnmounted(()=>changes.off('trial',update))
watch(connected,ok=>{invalidate();if(ok)void update()})
</script>

<template>
  <section class="studio">
    <div class="row">
      <h2>Agent 与试聊</h2><span class="tag">隔离模拟</span>
      <button class="end" :disabled="busy||!connected" @click="run(load)"><RefreshCw/>{{dirty||globalDirty?'放弃更改并刷新':'刷新'}}</button>
    </div>
    <p>使用固定示例回复，测试请求与费用流程。不会连接供应商、扣费或写入正式经历。</p>
    <div class="status" v-if="error||note"><span v-if="error" role="alert">{{error}}</span><span v-else role="status">{{note}}</span></div>
    <fieldset v-if="book && item" :disabled="busy||!connected">
      <div class="row">
        <select aria-label="选择 Agent" data-agent :value="item.id" :disabled="dirty||running"
          @change="select(($event.target as HTMLSelectElement).value)">
          <option v-if="!item.id" value="">新 Agent</option>
          <option v-for="a in book.items" :key="a.id" :value="a.id">{{a.name}}</option>
        </select>
        <button :disabled="dirty||running||globalDirty" data-copy @click="create(true)"><Copy/>复制</button>
        <button :disabled="dirty||running||globalDirty" @click="create(false)"><Plus/>新增</button>
        <button data-edit :disabled="running" @click="editing=!editing"><Feather/>{{editing?'返回试聊':'编辑设置'}}</button>
      </div>
      <form v-if="editing" @submit.prevent="save(item.id?'save':'create')">
        <div class="grid">
          <label>名称<input data-agent-name required maxlength="50" v-model.trim="item.name"></label>
          <label>职责<input required maxlength="300" v-model.trim="item.role"></label>
        </div>
        <label>提示词模板<textarea data-template rows="5" required maxlength="6000" v-model="item.template"></textarea></label>
        <div class="row">插入变量<button type="button" v-for="v in variables" :key="v" @click="item.template+='{{'+v+'}}'">{{v}}</button></div>
        <p>世界和人物来自九州仙途，selected_text 使用本次参考文字。模板与设置会随备份保存。</p>
        <div class="grid">
          <label>Agent 默认模型<select v-model="item.defaultTarget">
            <option :value="null">继承全局</option><option v-for="t in targets" :key="t.label" :value="t.value">{{t.label}}</option>
          </select></label>
          <label>温度<input required type="number" step="any" min="0" max="2" v-model.number="item.temperature"></label>
          <label>上下文预算<input required type="number" min="128" max="1000000" v-model.number="item.context"></label>
          <label>单次最大输出 Token<input required type="number" min="1" :max="item.context-1" v-model.number="item.output"></label>
        </div>
        <div class="row">
          <label><input type="checkbox" v-model="item.useSample">九州仙途资料</label>
          <label><input type="checkbox" v-model="item.useHistory">沿用试聊历史</label>
          <label><input type="checkbox" v-model="item.json">结构化 JSON</label>
        </div>
        <div class="row">
          <button class="primary" data-agent-save :disabled="!dirty||globalDirty">保存 Agent</button>
          <button type="button" v-if="dirty" @click="select(item.id)">放弃修改</button>
          <button type="button" v-if="preset" :disabled="globalDirty" @click="save('reset')">恢复预设</button>
          <button type="button" v-else-if="item.id" :disabled="globalDirty" @click="remove?save('delete'):remove=true">{{remove?'确认删除':'删除自定义 Agent'}}</button>
        </div>
        <div class="row">
          <label>全局默认<select v-model="globalTarget"><option :value="null">本地示例</option>
            <option v-for="t in targets" :key="t.label" :value="t.value">{{t.label}}</option></select></label>
          <button type="button" :disabled="!globalDirty||dirty" @click="save('global')">保存全局默认</button>
        </div>
      </form>
      <template v-else>
        <p v-if="dirty||globalDirty" role="alert">请先保存或放弃 Agent 设置修改。</p>
        <p>{{item.role}} · {{item.json?'JSON':'文本'}} · 最多输出 {{item.output}} Token</p>
        <article v-if="turn && previous" data-turn>
          <div class="row"><b>{{book.items.find(a=>a.id===turn?.agentId)?.name??'历史试聊'}}</b>
            <span class="tag">{{states[turn.state]}}</span>
            <button v-if="running" data-stop class="end" @click="command('stop')"><Square/>停止生成</button>
            <button v-else data-clear class="end" @click="command('clear')">清空试聊</button>
          </div>
          <details v-if="previous.history.length"><summary>前 {{previous.history.length/2}} 轮</summary>
            <p v-for="(line,i) in previous.history" :key="i">{{roles[line.role]}} · {{line.content}}</p>
          </details>
          <p class="copy">{{turn.text}}</p>
          <div class="copy reply" data-reply>{{turn.reply || (running?'正在等待模拟回复…':'未收到内容')}}</div>
          <p>{{turn.notice}} {{billing[previous.billingState??'']}} {{previous.amount!==null?money(previous.amount,previous.currency):''}}</p>
          <button v-if="turn.state==='draft'" @click="text=turn.text">将原输入带回编辑框</button>
        </article>
        <form @submit.prevent="prepare">
          <div class="grid">
            <label>本次模型<select v-model="target"><option :value="null">沿用 Agent 设置</option>
              <option v-for="t in targets" :key="t.label" :value="t.value">{{t.label}}</option></select></label>
            <label>模拟场景<select data-trial-mode v-model="scenario">
              <option value="ok">正常回复</option><option value="missing">缺少用量</option><option value="timeout">超时</option>
              <option value="disconnect">中途断流</option><option value="refuse">服务拒绝</option>
              <option value="limit">限流</option><option value="invalid">无效结果</option>
            </select></label>
          </div>
          <label>本次参考文字（可选）<input maxlength="4000" v-model="extra" placeholder="仅本次使用，请勿输入私人资料"></label>
          <label>试聊输入<textarea data-question rows="3" maxlength="6000" required v-model="text" placeholder="输入下一轮内容"></textarea></label>
          <div class="row">
            <label><input type="checkbox" v-model="stream">流式回复</label>
            <button class="end" data-plan :disabled="dirty||globalDirty||running||!text.trim()">预览完整请求</button>
          </div>
        </form>
        <article v-if="preview" data-request>
          <h3>{{preview.quote.service}} · {{preview.target.model}}</h3>
          <p>配置目标 {{preview.address}} · 实际仅发送至本机模拟器</p>
          <p>{{preview.reason}} · 温度 {{preview.temperature}} · {{preview.json?'JSON':'文本'}} · 省略历史 {{preview.omitted}} 轮</p>
          <div class="line" v-for="(m,i) in preview.messages" :key="i"><b>{{roles[m.role]}}</b><div class="copy">{{m.content}}</div></div>
          <p>预计输入 {{preview.quote.request.input}} + 最大输出 {{preview.quote.request.output}} Token · 模拟预留 {{money(preview.quote.estimate,preview.quote.price.accounting)}}</p>
          <p v-if="preview.quote.needsConfirmation" role="alert">超过单次提醒阈值，确认后仍需通过硬预算检查。</p>
          <div class="row">
            <button data-send class="primary" :disabled="running" @click="start"><Play/>{{preview.quote.needsConfirmation?'确认费用并试聊':'开始试聊'}}</button>
            <button @click="preview=undefined">取消</button>
          </div>
        </article>
        <p>切换 Agent、模型或配置后不沿用旧轮次。最近一轮保留本机恢复副本，清空试聊不删除模拟流水。</p>
      </template>
    </fieldset>
  </section>
</template>

<style scoped>
.studio { max-width:880px; min-width:0; overflow-wrap:anywhere; padding:12px 0 36px }
fieldset { border:none; min-width:0; padding:0; margin:0 }
.row { display:flex; align-items:center; flex-wrap:wrap; gap:10px }
.row>select { flex:1 }
.end { margin-left:auto }
.tag { padding:4px 9px; border-radius:6px; background:#33294d; color:#d0baff; font-size:13px }
form,article { padding:18px; background:#1a1e29; border:1px solid #373d50; border-radius:10px; margin:14px 0 }
.grid { display:grid; grid-template-columns:repeat(auto-fit,minmax(min(245px,100%),1fr)); gap:14px }
label { display:grid; gap:7px; min-width:0; color:#cbd0e1 }
.row label { display:flex; align-items:center }
form>label, form>.row { margin-top:14px }
input,textarea,select,button { font:inherit; color:inherit; min-width:0; border:1px solid #454b60; border-radius:6px; padding:9px }
input,select,textarea { background:#11141d; margin:0; accent-color:#b398ff }
textarea { line-height:1.7; resize:vertical }
button:hover { border-color:#b398ff }
button:disabled { opacity:.45 }
.primary { color:#17111f; background:#b398ff; font-weight:600 }
.copy { white-space:pre-wrap; line-height:1.8; user-select:text }
.reply,.line { background:#131620; padding:12px; border-radius:8px; margin-top:10px }
.line b,summary { color:#c9b6ff }
summary { cursor:pointer }
.status { position:sticky; top:0; padding:12px; background:#26293c; color:#a6dfcb; z-index:1 }
</style>

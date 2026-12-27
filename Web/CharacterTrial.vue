<script lang="ts">
// 离开角色详情时只保留未确认的操作号和期限，重新进入同一张卡仍须核对。
const pending=new Map<string,{id:string;until:number}>()
</script>
<script setup lang="ts">
import {computed,nextTick,onBeforeUnmount,ref,watch} from 'vue'
import {MessagesSquare,X} from '@lucide/vue'
import {api,connected} from './service'
import './chat.css'

type Target={provider:string;model:string}
type Part={text:string;reply:string;state:string;operation:string;notice:string;charge?:string}
type Page={rolledBack?:string;version:number;expires:string;draft:string;parts:Part[];models:{target:Target;service:string}[]
  available:{key:string;section:string;text:string}[]}
type Preview={id:string;expires:string;address:string;payload:unknown;quote:{service:string;estimate:number;budgetRevision:string
  price:{accounting:string};request:{input:number;output:number};needsConfirmation:boolean}}
const props=defineProps<{card:string;revision:string;number:number;loading:boolean}>()
const emit=defineEmits<{formal:[]}>()
const dialog=ref<HTMLDialogElement>(),panel=ref<HTMLElement>(),page=ref<Page>(),preview=ref<Preview>()
const online=ref(false),model=ref<Target>(),fragments=ref<string[]>([]),history=ref(true),stream=ref(true)
const text=ref(''),busy=ref(false),error=ref(''),confirm=ref(false),unknown=ref(''),saving=ref(false)
const key=computed(()=>({card:props.card,revision:props.revision,online:online.value}))
const last=computed(()=>page.value?.parts.at(-1))
const waiting=computed(()=>last.value?.state==='waiting')
const local={provider:'00000000-0000-0000-0000-000000000000',model:'demo'}
const post=(path:string,data:unknown)=>api('character-trial/'+path,data)
let epoch=0,readTicket=0,timer=0,expiry=0,delay=0
let writing:Promise<void>|undefined
type Snapshot={version:number;draft:string;text:string}
let attempt:Snapshot|undefined
const conflict=ref<Page>()
const identity=()=>JSON.stringify(key.value)
function reset(){preview.value=undefined;confirm.value=false;clearTimeout(delay)}
watch([text,fragments,history,stream],reset,{deep:true})
function clear(){
  epoch++;readTicket++;clearTimeout(timer);clearTimeout(expiry);reset()
  writing=undefined;attempt=undefined;saving.value=false;conflict.value=undefined
  page.value=undefined;text.value='';error.value='';unknown.value='';fragments.value=[]
}
function enter(live:boolean){
  clear();online.value=live;model.value=undefined
  for(const [id,item] of pending)if(item.until<=Date.now())pending.delete(id)
  unknown.value=pending.get(identity())?.id??''
}
function opened(){
  enter(false);busy.value=false
  dialog.value?.showModal()
  void load(true)
}
function limit(data:Page){
  clearTimeout(expiry)
  const seq=epoch
  expiry=window.setTimeout(()=>{
    if(seq!==epoch)return
    pending.delete(identity());clear();busy.value=false
    error.value='临时会话已到期，请重新打开。'
  },Math.max(0,Date.parse(data.expires)-Date.now()))
}
function mismatch(data:Page){
  conflict.value=data
  reset()
  throw new Error('已保存的草稿发生变化，请核对两份文字后再继续。')
}

// 状态查询只拥有当轮回复。保存和整页核对仍按各自的版本与票号处理。
const pollError=ref('')
watch([()=>waiting.value?last.value?.operation:undefined,connected],([operation,online],_,cleanup)=>{
  pollError.value=''
  if(!operation || !online)return
  const seq=epoch,controller=new AbortController()
  let timer=0,interval=600
  const active=()=>!controller.signal.aborted && seq===epoch && dialog.value?.open &&
    waiting.value && last.value?.operation===operation && Date.now()<Date.parse(page.value!.expires)
  async function refresh(){
    if(!active())return
    try{
      const data:Page=await api('character-trial/page',{key:key.value,target:model.value},
        AbortSignal.any([controller.signal,AbortSignal.timeout(10000)]))
      if(!active())return
      const part=data.parts.at(-1)
      if(!part || part.operation!==operation)throw Error()
      interval=600;pollError.value=''
      const items=page.value!.parts
      items[items.length-1]=part
      await nextTick()
      if(seq===epoch && panel.value && !preview.value && last.value?.operation===operation)
        panel.value.scrollTop=panel.value.scrollHeight
    }catch{
      if(!active())return
      pollError.value='暂时无法获取回复，正在重新核对。'
      interval=Math.min(interval*2,4800)
    }
    if(active())timer=window.setTimeout(refresh,interval)
  }
  timer=window.setTimeout(refresh,interval)
  cleanup(()=>{clearTimeout(timer);controller.abort()})
},{flush:'sync'})

// 保存核对、重连或冲突选择拿到的快照可能早于当轮终态。
function keepResult(data:Page){
  const current=last.value,part=data.parts.at(-1)
  if(current && current.state!=='waiting' && part?.operation===current.operation && part.state==='waiting')
    data.parts[data.parts.length-1]=current
}

// 只有版本与本次送出的快照同时匹配，才承认回包丢失的保存。编辑框始终保留后续输入。
async function reconcile(state:Page,seq:number){
  const snapshot=attempt!
  const data:Page=await post('page',{key:key.value,target:model.value})
  if(seq!==epoch || snapshot!==attempt)return false
  attempt=undefined
  if(data.version===snapshot.version && data.draft===snapshot.draft)return false
  if(data.version!==snapshot.version+1 || data.draft!==snapshot.text)mismatch(data)
  keepResult(data)
  state.version=data.version;state.draft=data.draft;state.parts=data.parts
  limit(data)
  return true
}
function save(){
  clearTimeout(timer)
  if(writing)return writing
  const state=page.value,seq=epoch
  if(conflict.value)return Promise.reject(new Error('请先核对已保存稿和当前输入。'))
  if(!state || unknown.value || !attempt && text.value===state.draft)return Promise.resolve()
  const input=key.value
  saving.value=true;readTicket++
  writing=(async()=>{
    if(attempt)await reconcile(state,seq)
    while(seq===epoch && text.value!==state.draft){
      const snapshot={version:state.version,draft:state.draft,text:text.value}
      attempt=snapshot
      try{
        const version=await post('input',{key:input,version:snapshot.version,text:snapshot.text})
        if(seq!==epoch)return
        if(version!==snapshot.version+1)throw Error('草稿版本未确认。')
        state.version=version;state.draft=snapshot.text;attempt=undefined
      }catch(e){
        if(seq!==epoch)return
        if(!connected.value || !await reconcile(state,seq))
          throw new Error(e instanceof TypeError?'暂时无法确认输入，请保留文字并重试。':(e as Error).message)
      }
    }
    if(seq===epoch)error.value=''
  })().finally(()=>{if(seq===epoch){writing=undefined;saving.value=false}})
  return writing
}
function edit(){
  clearTimeout(timer)
  const seq=epoch
  timer=window.setTimeout(()=>save().catch(()=>{
    if(seq===epoch)error.value='输入未确认，请保留文字并重试。'
  }),220)
}
function resolveConflict(keep:boolean){
  const data=conflict.value
  if(!data || busy.value)return
  keepResult(data)
  page.value=data;conflict.value=undefined;error.value='';readTicket++
  limit(data)
  if(!keep)text.value=data.draft
  else void act(async()=>{})
}
async function load(restore=false){
  const seq=epoch,ticket=++readTicket
  try{
    if(writing)await writing
    if(seq!==epoch || ticket!==readTicket)return
    if(attempt && page.value)await reconcile(page.value,seq)
    if(seq!==epoch || ticket!==readTicket)return
    const data:Page=await post('page',{key:key.value,target:model.value})
    if(seq!==epoch || ticket!==readTicket || !dialog.value?.open)return
    keepResult(data)
    const operation=unknown.value
    const rollback=operation && data.rolledBack===operation
    if(operation && !rollback && !data.parts.some(p=>p.operation===operation && p.charge)){
      limit(data)
      error.value='尚未确认原操作。可以先关闭，稍后核对，请勿重复发送。'
      return
    }
    if(operation)pending.delete(identity())
    unknown.value='';error.value=rollback?'原操作已回滚，未预留费用。已恢复草稿，请重新预览。':''
    const current=page.value
    if(current && !operation && text.value!==current.draft){
      if(current.version!==data.version || current.draft!==data.draft)mismatch(data)
      current.parts=data.parts
    }else if(restore || !current || operation || current.version!==data.version){
      page.value=data;text.value=data.draft
    }else current.parts=data.parts
    limit(data)
    await nextTick()
    if(seq===epoch && ticket===readTicket && panel.value && !preview.value && data.parts.length)
      panel.value.scrollTop=panel.value.scrollHeight
  }catch(e){if(seq===epoch && ticket===readTicket)error.value=(e as Error).message}
}
async function act(run:()=>Promise<void>){
  if(busy.value)return
  const seq=epoch
  busy.value=true
  try{error.value='';await save();if(seq===epoch)await run()}
  catch(e){if(seq===epoch)error.value=(e as Error).message}
  finally{if(seq===epoch)busy.value=false}
}
function switchTo(live:boolean){
  if(live===online.value || unknown.value)return
  void act(async()=>{enter(live);busy.value=false;await load(true)})
}
function choose(){
  reset();fragments.value=[]
  void act(()=>load(true))
}
function close(formal=false){
  void act(async()=>{clear();busy.value=false;dialog.value?.close();if(formal)emit('formal')})
}
function prepare(){
  if(unknown.value || !page.value)return
  void act(async()=>{
    reset()
    const seq=epoch
    const result:Preview=await post('preview',{input:{key:key.value,version:page.value!.version,text:text.value},
      target:online.value?model.value:local,fragments:fragments.value,history:history.value,stream:stream.value})
    if(seq!==epoch || !connected.value)return
    preview.value=result
    delay=window.setTimeout(()=>{if(seq===epoch){reset();error.value='预览已过期，请重新核对。'}},Math.max(0,Date.parse(result.expires)-Date.now()))
    await nextTick()
    if(seq===epoch && panel.value)panel.value.scrollTop=0
  })
}
function send(){
  const item=preview.value,seq=epoch
  if(!item || !connected.value || unknown.value)return
  if(item.quote.needsConfirmation && !confirm.value){confirm.value=true;return}
  void act(async()=>{
    if(item.id!==preview.value?.id)return
    let cost:string|undefined
    if(item.quote.needsConfirmation)cost=(await post('cost',{key:key.value,cost:{preview:item.id,estimate:item.quote.estimate,budget:item.quote.budgetRevision}})).cost
    if(seq!==epoch || item.id!==preview.value?.id)return
    readTicket++;unknown.value=item.id;reset()
    pending.set(identity(),{id:item.id,until:Date.parse(page.value!.expires)})
    try{await post('send',{key:key.value,preview:item.id,cost})}
    catch(e){
      if(seq!==epoch)return
      if((e as {status?:number}).status===400){pending.delete(identity());unknown.value='';throw e}
      error.value='发送结果未确认，请核对原操作。'
      return
    }
    if(seq===epoch)await load(true)
  })
}
function stop(){
  const seq=epoch
  void act(async()=>{await post('stop',{key:key.value,preview:last.value?.operation});if(seq===epoch)await load()})
}
watch(connected,ok=>{reset();if(ok && dialog.value?.open && !busy.value)void load(!page.value || !!unknown.value)})
watch(()=>[props.card,props.revision],()=>{clear();busy.value=false;dialog.value?.close()})
onBeforeUnmount(()=>{void save().catch(()=>{});clear()})
</script>
<template>
  <button class="outline" data-character-trial :disabled="loading || !connected" @click="opened"><MessagesSquare/>临时试聊</button>
  <Teleport to="body">
    <dialog ref="dialog" class="chat-sheet character-trial" aria-label="人物临时试聊" @cancel.prevent="close()">
      <header><h2>人物临时试聊 · 最新稿第 {{number}} 版</h2>
        <button data-trial-close aria-label="关闭临时试聊" :disabled="busy" @click="close()"><X/></button></header>
      <div class="sheet-body" ref="panel">
        <template v-if="preview">
          <h3>本轮{{online?'在线':'模拟'}}请求</h3>
          <p>{{preview.quote.service}} · {{preview.address}}</p>
          <p>{{preview.quote.request.input}} → ≤ {{preview.quote.request.output}} Token · {{online?'预留':'模拟金额'}} {{preview.quote.estimate}} {{preview.quote.price.accounting}}</p>
          <pre data-trial-payload>{{JSON.stringify(preview.payload,null,2)}}</pre>
        </template>
        <template v-else-if="page">
          <section v-if="conflict" data-trial-conflict>
            <b>已保存的另一份草稿</b><pre>{{conflict.draft || '（空白）'}}</pre>
            <p>下方输入尚未保存。请选择要保留的内容。</p>
            <button @click="resolveConflict(false)">采用已保存稿</button>
            <button @click="resolveConflict(true)">保存当前输入</button>
          </section>
          <div class="modes"><button data-trial-demo :aria-pressed="!online" :disabled="busy || !!unknown" @click="switchTo(false)">本地模拟</button>
            <button data-trial-online :aria-pressed="online" :disabled="busy || !!unknown" @click="switchTo(true)">在线试聊</button></div>
          <p>只用这张卡的最新稿，不带入分支经历。完全退出清理，关闭到托盘保留。最晚 {{new Date(page.expires).toLocaleString()}} 到期。</p>
          <p>{{online?'在线请求可能计费，清理试聊仍保留费用流水。':'本地固定示例，不联网。模拟记录不会发给在线模型。'}}</p>
          <select v-if="online" aria-label="试聊接收服务" v-model="model" :disabled="busy" @change="choose">
            <option :value="undefined">{{page.models.length?'选择接收服务和模型':'请先在设置中配置在线模型'}}</option>
            <option v-for="m in page.models" :key="m.target.provider+m.target.model" :value="m.target">{{m.service}} · {{m.target.model}}</option>
          </select>
          <details>
            <summary>本轮资料与历史 · 已选 {{fragments.length}} 段</summary>
            <p>只选择允许直接表达的公开原文，不自动提供姓名和备注。</p>
            <p v-if="!page.available.length">当前没有可用的公开片段。可直接试聊。</p>
            <label v-for="f in page.available" :key="f.key"><input type="checkbox" v-model="fragments" :value="f.key" :disabled="busy">{{f.section}} · {{f.text}}</label>
            <label><input type="checkbox" v-model="history" :disabled="busy">带入同一模型与资料范围下的近期试聊</label>
            <label><input type="checkbox" v-model="stream" :disabled="busy">优先流式回复</label>
          </details>
          <p v-if="!page.parts.length" class="empty">可以先问一句「今天过得怎么样？」</p>
          <section v-for="part in page.parts" :key="part.operation" data-trial-part>
            <div class="ask">{{part.text}}</div><div v-if="part.reply" class="answer">{{part.reply}}</div>
            <small>{{online?'在线':'本地模拟'}} · {{part.notice}} {{part.charge==='pending'?'用量待核对':part.charge==='settled'?'已结算':''}}</small>
          </section>
        </template>
        <p v-else-if="error" role="alert" class="unavailable">{{error}}</p>
        <p v-else>正在读取临时记录…</p>
      </div>
      <p v-if="page && (error || pollError) || !connected" role="alert">{{!connected?'连接中断，恢复后再核对。':error || pollError}}</p>
      <footer>
        <template v-if="preview">
          <p v-if="confirm">超过单次提醒，需单独批准 {{preview.quote.estimate}} {{preview.quote.price.accounting}}。</p>
          <button :disabled="busy" @click="reset">取消</button>
          <button data-trial-send :disabled="busy || !connected" class="primary" @click="send">{{confirm?'批准本次费用':online?'批准并发送':'开始模拟'}}</button>
        </template>
        <template v-else-if="unknown || !page">
          <button data-trial-check :disabled="busy || !connected" @click="load(true)">核对记录</button>
        </template>
        <template v-else>
          <textarea data-trial-input v-model="text" maxlength="8000" :readonly="busy" rows="2" placeholder="写一句试聊消息…" @input="edit"/>
          <button :disabled="busy || loading || !connected" data-trial-formal @click="close(true)">转入私聊 · 不带历史</button>
          <small v-if="saving">保存中</small>
          <button v-if="waiting" :disabled="busy" @click="stop">停止</button>
          <button v-else data-trial-preview class="primary" :disabled="busy || !connected || !text.trim() || online && !model" @click="prepare">预览请求</button>
        </template>
      </footer>
    </dialog>
  </Teleport>
</template>
<style scoped>
.character-trial {height:min(690px,91vh);width:min(600px,95vw);font-size:14px}
.sheet-body {flex:1}
h2 {font:600 18px var(--song);margin:0}
.modes {display:flex;gap:6px}
.modes [aria-pressed=true] {color:var(--accent);background:var(--selected)}
pre,section div {padding:10px 14px;white-space:pre-wrap;user-select:text;border-radius:12px;background:var(--input);margin:8px 0;overflow-wrap:anywhere}
section {padding:0}
section div {width:fit-content;max-width:90%}
section .ask {margin-left:auto;background:var(--selected)}
details,label {display:block;padding:6px 0}
summary {cursor:pointer;color:var(--accent)}
p,small {color:var(--secondary);margin:6px 0}
.empty {text-align:center;padding-top:14px}
.unavailable {margin:16px auto;max-width:32em;line-height:1.8}
[role=alert] {color:var(--warn);padding:0 16px}
footer textarea,select {width:100%;margin:0;padding:8px 12px;border-radius:9px;background:var(--input);border:1px solid var(--edge);resize:none}
footer button:first-of-type {margin-right:auto}
@media(max-height:550px){.chat-sheet footer,.chat-sheet header{padding:6px 12px}footer textarea{height:52px}}
</style>

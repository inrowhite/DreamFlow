<script setup lang="ts">
import { computed, nextTick, onMounted, onUnmounted, ref, watch } from 'vue'
import { ArrowRight, Feather, History, RefreshCw, Sparkles, Undo2, PanelRight, X } from '@lucide/vue'
import { api, changes, connected } from './service'
import type { World } from './context'
import { draft, type Fragment, type Level, type Receiver } from './profiles'
import { empty, labels, personKeys, worldKeys, purposes, selectedKeys, totals, creationStep, creationTexts, pendingJob, pendingResult, needsIdeaChoice, readyChoices, resultSummary, previousFill, type Previous, type Draft, type Target, type Job,
  type Preview, type Purpose } from './creation'
import CreationResult from './CreationResult.vue'
import ProfileEditor from './ProfileEditor.vue'
import ImageField from './ImageField.vue'

declare global { interface Window { flushCreation?:()=>Promise<boolean> } }
type Seed={cardId:string,id:string,name:string,level:Level}
const props=defineProps<{kind:'world'|'person',worlds:World[],search?:string,hideDrafts?:boolean,revisions?:{id:string,number:number}[],receivers?:Receiver[],fragments?:Fragment[],cards?:{id:string,worldId:string|null,archived:boolean}[]}>()
const emit=defineEmits<{saved:[id:string],dismissed:[]}>()
const person=props.kind==='person'
const all=person?personKeys:worldKeys
const dialog=ref<HTMLDialogElement>(),scroll=ref<HTMLElement>(),entry=ref<Draft>(),assistant=ref(true)
const m=computed(()=>entry.value?.content)
const promptDialog=ref<HTMLDialogElement>()
const prompt=ref<'idea'|'direction'>()
type DraftTitle={id:string,title:string,cardId:string|null,fromIdea:boolean,stage:string}
const draftList=ref<DraftTitle[]>([])
const showIdeas=ref(false)
const draftName=(d:DraftTitle)=>d.fromIdea && !showIdeas.value?'未命名':d.title
const draftTarget=(d:DraftTitle)=>{
  if(!d.cardId)return person?'新原型':'新世界'
  const id=props.cards?.find(c=>c.id===d.cardId)?.worldId
  return id?props.worlds.find(w=>w.id===id)?.settings.name??'世界版本':'原型新版'
}
const matched=computed(()=>draftList.value.filter(d=>draftName(d).toLowerCase().includes(props.search?.trim().toLowerCase()??'')))
const profileEditor=ref<InstanceType<typeof ProfileEditor>>()
const confirmations=ref<HTMLElement>()
const nameInput=ref<HTMLInputElement>()
const nameHint=ref('')
const prior=ref<Previous>()
const compareDialog=ref<HTMLDialogElement>()
const reverted=ref<Record<string,string[]>>({})
const sources=computed(()=>props.fragments?.filter(f=>f.revisionId===entry.value?.baseRevision)??[])
const subject=computed(()=>props.cards?.find(c=>c.id===entry.value?.cardId))
const owner=computed(()=>subject.value?.worldId)
const available=computed(()=>props.worlds.filter(w=>!w.archived && (!owner.value || w.id===owner.value)))
const paused=computed(()=>!!entry.value?.cardId && (!subject.value || subject.value.archived || !!owner.value && !available.value.length))
const failure=ref(''),status=ref(''),busy=ref(false),uploads=ref(0),dirty=ref(false),discarding=ref(false)
const agents=ref<{id:string,name:string}[]>([]),agent=ref('')
const local={provider:empty,model:'demo'}
const targets=ref<{value:Target,label:string}[]>([]),target=ref(local)
const keys=ref<string[]>([]),references=ref<string[]>([]),worldId=ref(''),blanks=ref(false),extra=ref(false)
const output=ref<number>(),stream=ref(false)
const preview=ref<Preview>(),cost=ref(false),jobs=ref<Job[]>([])
const task=ref(''),history=ref(false),chosen=ref<string[]>([])
// 草稿已写入并不代表页面已经拿到这一版的冲突比较。
const resultsRevision=ref('')
const comparing=computed(()=>dirty.value || resultsRevision.value!==entry.value?.revision)
const active=computed(()=>jobs.value.find(j=>j.taskId===task.value && !j.dismissed))
const opening=computed(()=>!!task.value && !active.value)
const ready=computed(()=>active.value?selectedKeys(active.value):[])
const choices=computed(()=>active.value?readyChoices(active.value,chosen.value):[])
const pending=computed(()=>pendingJob(jobs.value))
const step=computed(()=>creationStep(person,!!m.value?.focus,!!entry.value?.cardId,preview.value?.purpose,active.value))
const canUndo=computed(()=>prior.value && !dirty.value && prior.value.revision===entry.value?.revision)
const baseNumber=computed(()=>props.revisions?.find(r=>r.id===entry.value?.baseRevision)?.number)
const destination=computed(()=>!person?'新建世界':!entry.value?.cardId?'新建角色原型':
  owner.value?'世界版本 · '+(available.value[0]?.settings.name??'已归档'):'角色原型 · 新版')
const stages=person
  ? [['direction','构思方向'],['generate','生成档案'],['review','预览填入'],['save','保存角色']]
  : [['generate','生成设定'],['review','预览填入'],['save','保存世界']]
const generateLabel=computed(()=>{
  if(!person)return '生成世界草稿'
  if(!keys.value.length)return '补全所选项'
  if(keys.value.length!==all.length)return (m.value?.focus?'按方向补全':'补全所选项')+' · '+keys.value.length
  return m.value?.focus?'根据方向生成角色档案':'直接生成角色档案'
})
const overwrites=computed(()=>active.value?.items.filter(i=>i.state==='ready' && i.before.trim())??[])
const fillLabel=computed(()=>overwrites.value.length?
  (ready.value.length===1?'替换草稿'+(person && ready.value[0]!=='name'?'首段':'原文'):'填入并替换已有内容'):
  active.value?.items.some(i=>i.state==='conflict')?'填入可用项':
  person?'全部填入角色档案':'全部填入世界草稿')
const running=computed(()=>jobs.value.some(j=>j.stage!=='finished'))
const locked=computed(()=>busy.value || !!uploads.value)
const waiting=computed(()=>jobs.value.some(j=>pendingResult(j) && j.stage==='finished'))
let timer=0, polling=0, writing:Promise<void>|undefined, changesNo=0, reading=0, patching=false
const bridge=(window as any).chrome?.webview
let previous:Record<string,string>={}, unconfirmed:Record<string,string>={}
function recordText(d:Draft){
  if(!bridge)return
  const current=creationTexts(d.content)
  let changed=false
  for(const [key,value] of Object.entries(current)){
    if(value!==previous[key]){
      unconfirmed[key]=value
      changed=true
    }
  }
  for(const key of Object.keys(previous)){
    if(!(key in current)){
      delete unconfirmed[key]
      changed=true
    }
  }
  previous=current
  if(changed)bridge.postMessage('creation:'+JSON.stringify(Object.keys(unconfirmed).length?
    {id:d.id,revision:d.revision,kind:d.kind,...unconfirmed}:null))
}
function acknowledge(){
  if(Object.keys(unconfirmed).length)bridge?.postMessage('creation:null')
  unconfirmed={}
}
const errorText=(e:unknown)=>e instanceof Error && e.message && !(e instanceof TypeError || e instanceof SyntaxError)?
  e.message:'连接中断，请重试读取。若保存结果未知，保留原稿并重试原操作。'
function imageBusy(on:boolean){ uploads.value+=on?1:-1 }
async function list(){
  try{draftList.value=await api('creation/list/'+props.kind)}
  catch(e){ failure.value=errorText(e) }
}
async function models(){
  const book=await api('agents')
  agents.value=book.items
  const providers:{id:string,spec:{name:string,models:{modelId:string}[]}}[]=await api('providers')
  targets.value=providers.flatMap(p=>p.spec.models.map(model=>({value:{provider:p.id,model:model.modelId},
    label:p.spec.name+' · '+model.modelId+' · '+p.id.slice(0,6)})))
}
function replace(d?:Draft){
  patching=true
  previous=d?creationTexts(d.content):{}
  acknowledge()
  entry.value=d
  dirty.value=false
  patching=false
}
async function open(ai=true,seed?:Seed,existing?:Draft,record?:string){
  if(entry.value)return
  failure.value=status.value=''
  assistant.value=ai
  showIdeas.value=false
  prior.value=undefined;reverted.value={};nameHint.value=''
  agent.value=person?'character':'world'
  target.value=local
  references.value=[];keys.value=[...all];worldId.value='';stream.value=blanks.value=discarding.value=false
  chosen.value=[];task.value='';history.value=false;jobs.value=[];output.value=undefined;invalidate()
  extra.value=!!(seed || existing?.cardId)
  if(extra.value)keys.value=[]
  const source=props.fragments?.filter(f=>f.revisionId===seed?.id)??[]
  replace(existing??{id:crypto.randomUUID(),kind:props.kind,revision:empty,cardId:seed?.cardId??null,baseRevision:seed?.id??null,
    content:{name:seed?.name??'',idea:'',focus:'',background:'',rules:'',isMain:false,portrait:null,avatar:null,
      archive:person?draft(seed?.level??'normal',source,false):null}})
  await nextTick()
  dialog.value?.showModal()
  dialog.value?.querySelector<HTMLElement>(ai?'[data-idea]':'[data-name]')?.focus()
  void models().catch(e=>failure.value=errorText(e))
  if(existing){
    const current=entry.value
    await refresh()
    if(current===entry.value && !dirty.value && !preview.value && !busy.value && !history.value && !task.value){
      const requested=record?jobs.value.find(j=>j.taskId===record && !j.dismissed):pending.value
      if(requested)show(requested)
      else if(record)failure.value='这笔记录已不可用，请核对本稿记录。'
    }
  }
}
defineExpose({open,resume})
async function resume(id:string,record?:string){
  try{
    const existing:Draft=await api('creation/'+id)
    if(existing.kind!==props.kind)throw new Error('草稿类型不匹配，请刷新列表。')
    await open(true,undefined,existing,record)
  }
  catch(e){failure.value=errorText(e)}
}
let previewSerial=0
function invalidate(){
  previewSerial++
  preview.value=undefined
  cost.value=false
}
watch(available,()=>{
  if(worldId.value && !available.value.some(w=>w.id===worldId.value))worldId.value=''
})
watch(paused,invalidate)
watch([agent,target,keys,references,worldId,blanks,output,stream],invalidate,{deep:true,flush:'sync'})
watch(m,()=>{
  if(patching || !entry.value)return
  changesNo++
  dirty.value=true
  recordText(entry.value)
  status.value=''
  invalidate()
  window.clearTimeout(timer)
  timer=window.setTimeout(()=>{void flush()},320)
},{deep:true,flush:'sync'})

// 串行暂存。网络往返期间的后续输入继续排队，旧响应只推进修订，不回填编辑器。
async function flush(force=false):Promise<boolean>{
  window.clearTimeout(timer)
  try{
    while(entry.value && (writing || dirty.value || force && entry.value.revision===empty)){
      if(!writing){
        const current=entry.value, n=changesNo
        writing=api('creation/draft',current).then((d:Draft)=>{
          if(current!==entry.value)return
          current.revision=d.revision
          dirty.value=n!==changesNo
          if(!dirty.value){acknowledge();void refresh()}
        }).finally(()=>writing=undefined)
      }
      await writing
    }
    return true
  }catch(e){ failure.value=errorText(e);return false }
}
async function refresh(){
  const d=entry.value
  if(!d || d.revision===empty || dirty.value)return
  const n=++reading,revision=d.revision
  try{
    const result:Job[]=await api('creation/'+d.id+'/results')
    if(entry.value===d && n===reading && !dirty.value && d.revision===revision) {
      resultsRevision.value=revision
      jobs.value=result
      if(active.value)chosen.value=choices.value
      else if(result.some(j=>j.taskId===task.value && j.dismissed))show()
    }
  }catch(e){if(entry.value===d)failure.value=errorText(e)}
}
async function run(fn:(d:Draft)=>Promise<void>,persist=true){
  if(locked.value || !entry.value)return
  busy.value=true
  failure.value=status.value=''
  try{
    if(!persist || await flush(true)) await fn(entry.value!)
  }catch(e){await refresh();failure.value=errorText(e)}
  finally{busy.value=false}
}
function finish(id?:string){
  dialog.value?.close()
  replace()
  prior.value=undefined;reverted.value={}
  jobs.value=[]
  void list()
  if(id)emit('saved',id)
  else emit('dismissed')
}
function leave(){
  void run(async()=>{ if(await flush())finish() },false)
}
function ask(mode:'idea'|'direction'){
  prompt.value=mode
  promptDialog.value?.showModal()
}
function chooseDirection(){
  if(!active.value || !choices.value.length)return
  if(m.value?.focus.trim())ask('direction')
  else decide(active.value,choices.value)
}
function confirmChoice(){
  promptDialog.value?.close()
  if(prompt.value==='idea')close(true,true)
  else if(active.value && choices.value.length)decide(active.value,choices.value)
}
function checkLength(e:ClipboardEvent){
  const input=nameInput.value
  if(!input || !e.clipboardData)return
  const length=input.value.length-((input.selectionEnd??0)-(input.selectionStart??0))+e.clipboardData.getData('text/plain').length
  if(length>80){
    e.preventDefault()
    nameHint.value='粘贴后超过 80 个字符，已保留原输入。请缩短后再粘贴。'
  }
}
function verifyForm(){
  if(!m.value?.name.trim() && (!person || !!entry.value?.cardId ||
    !(m.value?.portrait || m.value?.avatar || m.value?.idea.trim() || m.value?.archive?.fragments.some(f=>f.text.trim())))){
    if(matchMedia('(max-width:1020px)').matches) assistant.value=false
    nameHint.value=person && !entry.value?.cardId?'请填写姓名，或添加人物资料、灵感或图片。':'请填写 1 至 80 个字符的名称。'
    void nextTick(()=>nameInput.value?.focus())
    return false
  }
  const message=profileEditor.value?.verify()
  if(message){failure.value=message;return false}
  return true
}
function close(save:boolean,useIdea=false){
  if(save && paused.value)return
  if(save && !verifyForm())return
  if(save && !useIdea && entry.value && needsIdeaChoice(entry.value)){
    ask('idea')
    return
  }
  void run(async d=>{
    if(!save){
      window.clearTimeout(timer)
      if(writing)await writing
      if(d.revision===empty){finish();return}
    }
    const result=await api('creation/'+(save?'save':'discard'),{id:d.id,revision:d.revision,useIdea})
    finish(save?result.id:undefined)
  },save)
}
function undo(){
  const last=prior.value
  if(!last || locked.value)return
  if(!canUndo.value){compareDialog.value?.showModal();return}
  void run(async d=>{
    if(d.id!==last.id || d.revision!==last.revision || dirty.value)return
    const next:Draft=await api('creation/undo',last)
    replace(next)
    prior.value=undefined
    reverted.value[last.resultId]=last.items.map(i=>i.key)
    invalidate()
    status.value='已撤回本次填入 · 只还原文字，正式档案和费用未变'
    show()
    await refresh()
    await nextTick()
    reveal(last.items.map(i=>i.key))
  })
}
function shortcut(e:KeyboardEvent){
  if(e.isComposing || e.keyCode===229 || promptDialog.value?.open || compareDialog.value?.open)return
  if(e.ctrlKey && e.key.toLowerCase()==='s'){
    e.preventDefault()
    if(!locked.value) void flush().then(ok=>{if(ok && entry.value && !dirty.value && entry.value.revision!==empty)status.value='草稿已暂存 · 尚未正式保存'})
  }
}
function top(){void nextTick(()=>scroll.value?.scrollTo(0,0))}
function show(job?:Job){
  task.value=job?.taskId??''
  history.value=false
  chosen.value=[]
  top()
}
function toggleHistory(){
  history.value=!history.value
  top()
}
function scope(){
  extra.value=true
  void nextTick(()=>scroll.value?.querySelector('.scope')?.scrollIntoView({block:'start'}))
}
function reveal(keys:string[]){
  const section=keys.find(k=>k!=='name')??'name'
  const field=dialog.value?.querySelector<HTMLElement>(person && section!=='name'?
    '.paper [data-section="'+section+'"]':'.paper [data-'+section+']')
  if(field instanceof HTMLDetailsElement)field.open=true
  field?.scrollIntoView({block:'start'})
}
function prepare(paths=false){
  if(paused.value)return
  void run(async d=>{
    const purpose:Purpose=!person?'InitializeWorld':paths?'Directions':keys.value.length===all.length?'CreateCharacter':'ReviseCharacter'
    invalidate()
    const seq=previewSerial
    const result=await api('creation/preview',{id:d.id,revision:d.revision,purpose,agentId:agent.value,target:target.value,
      keys:paths?[]:keys.value,blanks:!paths && blanks.value,references:references.value,
      worldId:worldId.value||null,output:output.value||0,stream:stream.value})
    if(seq!==previewSerial || paused.value || !connected.value)return
    preview.value=result
    top()
  })
}
function start(){
  const p=preview.value
  if(!p || paused.value)return
  void run(async()=>{
    if(preview.value!==p)return
    const approveCost=cost.value
    invalidate()
    const result:{task:string}=await api('creation/start',{id:p.id,confirmed:true,approveCost})
    task.value=result.task
    chosen.value=[]
    top()
    references.value=[];worldId.value=''
    // SignalR 可能在本次查询结束前触发更新。始终按本次返回的任务号等待最新快照。
    await refresh()
  })
}
function decide(j:Job,picks:string[],dismiss=false){
  if(!dismiss && j.purpose!=='Directions' && comparing.value)return
  void run(async d=>{
    const paths=j.purpose==='Directions'
    const next:Draft=await api('creation/decide',{id:d.id,revision:d.revision,resultId:j.resultId,keys:picks,dismiss,
      replaceDirection:paths && j.accepted.length>0})
    if(!dismiss){
      prior.value=previousFill(d,j,picks,next)
      replace(next)
      invalidate()
      status.value=paths?'方向已选，尚未填入角色档案':'已填入草稿 · 可继续编辑，保存后才生效'
    }
    if(dismiss || paths)show()
    await refresh()
    if(!dismiss && !paths){
      await nextTick()
      reveal(picks)
      if(!ready.value.length)top()
    }
  })
}
function stop(j:Job) {
  void run(async d=>{await api('creation/'+d.id+'/stop/'+j.taskId,{});await refresh()},false)
}
const params=computed(()=>Object.entries(preview.value?.payload??{}).filter(([key])=>key!=='messages' && key!=='model'))
const showAll=()=>{keys.value=[...all]}
const onSave=async()=>!locked.value && await flush()
onMounted(()=>{
  window.flushCreation=onSave
  changes.on('creation',refresh)
  changes.on('archive',invalidate)
  polling=window.setInterval(()=>{if(running.value || opening.value)void refresh()},1600)
  void list()
})
watch(connected,ok=>{if(ok)void flush().then(()=>refresh());else invalidate()})
onUnmounted(()=>{
  if(window.flushCreation===onSave)delete window.flushCreation
  prior.value=undefined
  window.clearInterval(polling)
  changes.off('creation',refresh)
  changes.off('archive',invalidate)
  void flush()
})
</script>
<template>
  <div class="shelf" v-if="draftList.length && !entry && !hideDrafts">
    <span><Feather :size="16"/>草稿 · {{matched.length}}</span>
    <button v-if="draftList.some(d=>d.fromIdea)" class="idea-peek" data-show-ideas :aria-pressed="showIdeas" @click="showIdeas=!showIdeas">{{showIdeas?'收起灵感':'显示灵感'}}</button>
    <div class="drafts">
      <button v-for="d in matched" :key="d.id" data-resume @click="resume(d.id)" :title="draftName(d)+' · '+draftTarget(d)">
        <span>{{draftName(d)}}</span><small>{{draftTarget(d)}} · {{d.stage}}{{matched.some(x=>x.id!==d.id && draftName(x)===draftName(d))?' · '+d.id.slice(0,6):''}}</small>
      </button>
      <small v-if="!matched.length">没有匹配的草稿</small>
    </div>
  </div>
  <p v-if="failure && !entry" role="alert">{{failure}}<button @click="list">刷新草稿</button></p>
  <dialog v-if="entry && m" ref="dialog" class="wide studio" :class="{solo:!assistant}" aria-label="创作草稿" @cancel.prevent="leave" @keydown="shortcut">
    <div class="line spread head">
      <div class="work-title"><h2>{{ person?(entry.cardId?'编辑角色':'创建角色'):'创建世界' }}</h2>
        <span :title="destination">{{destination}}{{baseNumber?' · 基于第 '+baseNumber+' 版':''}}</span></div>
      <div class="line">
        <button data-toggle-assistant :aria-pressed="assistant" @click="assistant=!assistant"><PanelRight :size="16"/><span class="wide-label">{{assistant?'收起助手':'AI 助手'}}</span><span class="compact-label">{{assistant?'查看手稿':'AI 助手'}}</span></button>
        <button data-leave :disabled="locked" @click="leave">留稿关闭</button>
        <button :class="!assistant||step==='save'?'primary':'formal'" :data-save-person="person?'':undefined" data-formal :disabled="locked || !connected || paused" @click="close(true)">
          {{person?(entry.cardId?'保存新版':'保存角色'):'保存世界'}}
        </button>
      </div>
    </div>
    <fieldset :disabled="busy" class="grant-check" ref="confirmations"></fieldset>
    <div class="line note">
      <span v-if="failure" role="alert">{{failure}}</span>
      <span v-else-if="paused" role="status">人物或所属世界已归档或暂不可用。可保留本机草稿，恢复后再生成或正式保存。</span>
      <span v-else-if="status" role="status">{{status}}</span>
      <small v-else>{{dirty?'正在暂存…':entry.revision===empty?'尚未保存 · 可直接手写':'本机草稿已暂存 · 尚未正式保存'}}
        {{entry.cardId?' · 新版不会自动应用到已有实例':''}}</small>
      <small v-if="waiting || running">{{ running?'正在生成 · ':'' }}保存只写入当前手稿，未填入的建议会关闭</small>
      <button v-if="prior" class="undo" data-undo :disabled="locked" @click="undo"><Undo2/>
        {{canUndo?'撤回上次填入':'对照填入前'}}</button>
      <button v-if="!discarding" :disabled="locked" class="discard" @click="discarding=true">放弃草稿</button>
      <div class="line discard" v-else>
        <small>删除整份草稿及待选建议？</small><button @click="discarding=false">保留</button>
        <button data-discard :disabled="locked" @click="close(false)">确认放弃</button>
      </div>
    </div>
    <fieldset :disabled="busy" class="columns">
      <div class="paper">
        <div v-if="entry.cardId" class="context">
          {{m.name||'未命名角色'}} · 外观及关系保持原状
        </div>
        <label><span class="line spread"><b>{{person?'角色名称':'世界名称'}}</b><small>{{m.name.length}} / 80</small></span>
          <input ref="nameInput" data-name v-model="m.name" maxlength="80" @paste="checkLength" @input="nameHint=''" :placeholder="person?'可先留空，稍后再取名':'可以由 AI 建议名称'"/></label>
        <small v-if="nameHint" role="alert">{{nameHint}}</small>
        <small v-else-if="person && !entry.cardId && !m.name.trim()">有资料或图片时可先保存为「未命名角色」。</small>
        <template v-if="m.archive">
          <div v-if="!entry.cardId" class="art-row">
            <ImageField label="立绘" v-model="m.portrait" @busy="imageBusy"/>
            <ImageField label="头像" v-model="m.avatar" @busy="imageBusy"/>
          </div>
          <small v-if="!entry.cardId">图片仅留本机 · 点击、拖放或粘贴 PNG / JPEG / WebP</small>
          <ProfileEditor ref="profileEditor" :confirm-target="confirmations" @corrected="failure=''" :archive="m.archive" :source="sources" :copy="false" :receivers="receivers??[]"/>
        </template>
        <template v-else>
          <label>世界背景与创作建议<textarea rows="7" data-background v-model="m.background" maxlength="20000" placeholder="时代、环境、势力、人物与尚未解决的冲突…"/></label>
          <label>世界规则<textarea rows="5" data-rules v-model="m.rules" maxlength="20000" placeholder="什么是可能的？它需要付出什么代价？"/></label>
          <label class="check"><input type="checkbox" v-model="m.isMain"/>标记为主世界</label>
          <ImageField label="世界封面" v-model="m.avatar" @busy="imageBusy"/>
          <small>只保存世界设定。建议中的人物、关系和日程不会开始运行。</small>
        </template>
      </div>
      <div v-show="assistant" class="assistant">
        <div class="assistant-head">
          <div class="line spread">
            <h3><Sparkles/>{{person?'AI 人物设计助手':'AI 世界构建助手'}}</h3>
            <div class="line" v-if="!preview">
              <button v-if="jobs.length" data-records :aria-pressed="history" @click="toggleHistory"><History/>{{history?'返回':'记录 · '+jobs.length}}</button>
              <button v-if="entry.revision!==empty" title="刷新结果" aria-label="刷新结果" @click="refresh"><RefreshCw/></button>
            </div>
          </div>
          <ol v-if="!history" class="steps" aria-label="创作进度">
            <li v-for="([key,label],index) in stages" :key="key" :aria-current="key===step?'step':undefined">
              <span>{{index+1}}</span>{{label}}
            </li>
          </ol>
        </div>
        <div class="helper" ref="scroll">
          <div class="proof" v-if="preview" data-proof>
            <div class="line spread"><b>预览{{purposes[preview.purpose]}} · 1 次请求</b><button aria-label="返回修改" @click="invalidate"><X :size="18"/></button></div>
            <p>{{target.provider===empty?'本地示例 · 不联网 · 不扣费':preview.quote.service}} · {{preview.payload.model}} · {{preview.agent}}</p>
            <small>{{ preview.address }}{{target.provider!==empty?'/chat/completions':''}}</small>
            <small v-if="target.provider!==empty">服务修订 {{preview.quote.providerRevision}}</small>
            <p>预估 {{preview.quote.price.accounting}} {{preview.quote.estimate}} · 输入约 {{preview.quote.request.input}} / 输出上限 {{preview.quote.request.output}} Token</p>
            <small>返回范围 · {{preview.keys.map(k=>labels[k]).join('、')}}</small>
            <small class="warn" v-if="preview.omitted">已排除 {{preview.omitted}} 个仅本地、未分类、混合或未获当前授权的片段。</small>
            <small v-if="preview.notShared.length" class="warn" data-not-shared>
              {{preview.notShared.map(k=>labels[k]).join('、')}}的原文{{person?'（档案组只指首段）':''}}未作为参考发送，建议可能改变原有事实。请核对差异，或返回调整参考范围。
            </small>
            <div class="messages">
              <template v-for="(line,i) in preview.payload.messages" :key="i">
                <details v-if="line.role!=='user' && target.provider===empty">
                  <summary>系统提示</summary><p>{{line.content}}</p>
                </details>
                <template v-else><small>{{ line.role==='user'?'本次资料和要求':'系统提示' }}</small><p>{{line.content}}</p></template>
              </template>
              <details :open="target.provider!==empty"><summary>本次参数</summary>
                <div v-for="[name,value] in params" :key="name"><small>{{name}} = {{JSON.stringify(value)}}</small></div>
              </details>
            </div>
          </div>
          <template v-else-if="history">
            <b>本稿记录 · {{m.name||'未命名'}} · {{jobs.length}} 笔</b>
            <small>仅当前草稿。方向原文最多保留 24 小时，正式保存或放弃整稿会结束回看。已用完的建议只留记录。</small>
            <small>{{totals(jobs).join(' / ')}}</small>
            <button v-for="(j,index) in jobs" :key="j.taskId" class="record" :disabled="j.dismissed" :data-record="j.purpose" @click="show(j)">
              <span class="line spread"><b>第 {{jobs.length-index}} 笔 · {{purposes[j.purpose]}}</b><small>{{new Date(j.created).toLocaleString()}}</small></span>
              <span>{{reverted[j.resultId]?.length?'已撤回部分或全部文字 · 可查看记录':resultSummary(j)}}</span>
              <small>{{j.online?j.service:'本地示例 · 不扣费'}} · {{j.model}} · {{j.currency}} {{j.amount??j.estimate}} {{j.billing==='settled'?'已结算':j.billing==='released'?'已释放预留':'预估 · 未结算'}}</small>
            </button>
          </template>
          <p v-else-if="opening" role="status">请求已提交，正在读取本次结果…</p>
          <CreationResult v-else-if="active" :undone="reverted[active.resultId]??[]" :key="active.taskId" :job="active" v-model="chosen" :dirty="comparing"
            @fill="decide(active,[$event])" @dismiss="decide(active,[],true)"/>
          <template v-else>
            <button v-if="pending" class="pending" @click="show(pending)">
              {{purposes[pending.purpose]}} · {{resultSummary(pending)}}<ArrowRight/>
            </button>
            <div class="model-state" :class="{warn:target.provider!==empty}">{{target.provider===empty?'本地固定示例 · 不联网 · 不扣费':'在线模型 · 发送可能产生费用'}}</div>
            <label><b>{{entry.cardId?'灵感与补充要求':'从一句灵感开始'}}</b>
              <textarea data-idea v-model="m.idea" maxlength="6000" rows="3"
                :placeholder="person?'外冷内热、背负灭门之仇的女剑仙…':'灵气渐枯，各宗门暗中争夺最后的灵脉…'"/>
            </label>
            <label v-if="m.focus">已选方向 · 可继续改写
              <textarea data-focus-text rows="4" maxlength="12000" v-model="m.focus"/>
            </label>
            <button v-if="m.focus" class="clear" @click="m.focus=''">清空方向</button>
            <div class="line">
              <select v-model="target" class="grow" aria-label="接收服务和模型" data-model>
                <option :value="local">本地示例 · 固定回复</option>
                <option v-for="t in targets" :key="t.label" :value="t.value">{{t.label}}</option>
              </select>
              <button @click="extra=!extra" :aria-expanded="extra" data-scope>{{extra?'收起范围':'范围与模型'}}</button>
            </div>
            <div v-if="!extra" class="scope-summary"><b>允许修改 · {{keys.length}} 项</b>
              <p>{{keys.map(k=>labels[k]).join('、')||'尚未选择'}}</p>
              <small v-if="person">本次参考 · {{[...references.map(k=>labels[k]),...(worldId?['世界设定']:[])].join('、')||'未选择资料'}}。每组只改首段。</small>
            </div>
            <div v-if="extra" class="scope">
              <div class="line spread"><b>允许修改</b><button @click="showAll">全选</button><button @click="keys=[]">清空</button></div>
              <div class="line">
                <button v-for="k in all" :key="k" :aria-pressed="keys.includes(k)" :data-write="k"
                  @click="keys=keys.includes(k)?keys.filter(x=>x!==k):[...keys,k]">{{labels[k]}}</button>
              </div>
              <label class="check"><input type="checkbox" v-model="blanks" data-blanks/>只补空白{{person?'主片段':''}}</label>
              <small v-if="person">每组只改首个片段，附加片段原样保留。新文字未分类、仅本地。</small>
              <template v-if="person">
                <b>本次参考 · 需另选</b>
                <div class="line">
                  <label v-for="k in personKeys" :key="k" class="check">
                    <input type="checkbox" v-model="references" :value="k"/>{{labels[k]}}
                  </label>
                </div>
                <small>姓名按本次勾选。资料组只读已分类且授权给当前服务的片段，包括已获授权的秘密。本地示例不读取档案片段。</small>
                <select v-if="available.length" v-model="worldId" aria-label="本次参考世界">
                  <option value="">不引用世界</option>
                  <option v-for="w in available" :key="w.id" :value="w.id">本次共享背景与规则 · {{w.settings.name}} · {{w.id.slice(0,6)}}</option>
                </select>
              </template>
              <div class="pair">
                <label>Agent<select v-model="agent"><option v-for="a in agents" :key="a.id" :value="a.id">{{a.name}}</option></select></label>
                <label>本次输出 Token<input type="number" v-model="output" min="1" placeholder="按深度和范围"/></label>
              </div>
              <label class="check"><input type="checkbox" v-model="stream"/>流式接收 · 收齐后显示差异</label>
            </div>
            <small>灵感和方向随草稿保留。{{person && !entry.cardId?'档案为空时，保存前可选择把灵感写入基础资料。':''}}每次发送前可核对内容与费用。</small>
          </template>
        </div>
        <div class="actions" data-actions>
          <template v-if="preview">
            <small>{{target.provider===empty?'本地示例 · 不扣费':preview.quote.service}} · 预估 {{preview.quote.price.accounting}} {{preview.quote.estimate}}</small>
            <small>{{target.provider===empty?'本地固定示例，不联网。':'只发送一次。发送后无法撤回，停止仍可能计费。'}}</small>
            <label class="check warn" v-if="preview.quote.needsConfirmation"><input type="checkbox" data-cost v-model="cost"/>超过单次提醒，确认本次预估费用</label>
            <div class="line">
              <button data-start class="primary" :disabled="locked || preview.quote.needsConfirmation && !cost" @click="start">
                {{target.provider===empty?'开始模拟':'确认本次在线发送'}}
              </button><button @click="invalidate">返回修改</button>
            </div>
          </template>
          <button v-else-if="history" @click="toggleHistory">返回{{active?'当前结果':'创作'}}</button>
          <button v-else-if="opening" @click="show()">返回创作</button>
          <template v-else-if="active">
            <div v-if="active.stage!=='finished'" class="line spread">
              <button @click="show()">返回创作</button>
              <button class="secondary" @click="stop(active)">停止生成</button>
            </div>
            <template v-else-if="active.purpose==='Directions' && ready.length">
              <small>{{active.accepted.length?'改选不发送请求、不计费，角色档案保持不变。':'这一步只选构思，下一步再生成角色档案。'}}</small>
              <div class="line">
                <button @click="show()">返回创作</button>
                <button class="primary" data-fuse :disabled="!choices.length || dirty || locked" @click="chooseDirection">
                  {{choices.length>1?'融合所选方向 · '+choices.length:active.accepted.length?'改选此方向':'选择此创作方向'}}<ArrowRight/>
                </button>
              </div>
            </template>
            <template v-else-if="ready.length">
              <small v-if="overwrites.length" class="warn">将替换 {{overwrites.length}} 项已有文字{{person?'，档案只改首段，未分类、仅本机':''}}。仅更新草稿。</small>
              <small v-else>只填入草稿，冲突项保持原样。保存前仍可编辑。</small>
              <div class="line">
                <button @click="show()">返回创作</button>
                <button class="primary" data-all :disabled="comparing || locked" @click="decide(active,ready)">
                  {{fillLabel}} · {{ready.length}}
                </button>
              </div>
            </template>
            <template v-else>
              <template v-if="step==='save'">
                <small v-if="reverted[active.resultId]?.length" class="done">本次填入有撤回，请核对当前手稿。</small>
                <small v-else class="done" data-filled :title="m.name">{{status.startsWith('已填入')?'已填入草稿':'曾填入草稿'}} · {{m.name||'未命名'}} · 请核对后{{entry.cardId?'保存新版':person?'保存角色':'保存世界'}}</small>
                <small>本笔曾填入 {{active.accepted.length}} 项。正式保存后结束本稿回看与撤回。</small>
              </template>
              <small v-else-if="active.items.some(i=>i.state==='conflict')" class="warn">手稿已变，冲突项不会覆盖当前内容。</small>
              <div class="line">
                <button class="secondary" @click="show()">{{step==='save'?'继续完善':'返回创作'}}</button>
                <button v-if="step==='save'" @click="assistant=false;reveal(['name'])">核对手稿</button>
              </div>
            </template>
          </template>
          <template v-else>
            <small v-if="!keys.length">请先选择要补全的资料。{{person?'也可以只构思方向。':''}}</small>
            <small v-else-if="m.focus">已选方向 · 本次可改 {{keys.length}} 项。生成后先看差异，再填入手稿。</small>
            <small v-else-if="person && !entry.cardId">先比较三个方向，也可以直接生成角色档案。</small>
            <small v-else>本次可改 {{keys.length}} 项 · 生成后先看差异，再填入手稿。</small>
            <div class="line">
              <button v-if="person" :class="step==='direction'?'primary':'secondary'" data-paths :disabled="locked || paused" @click="prepare(true)">
                {{m.focus?'继续细化方向':'探索三个方向'}}
              </button>
              <button v-if="!keys.length" class="primary" data-choose-scope @click="scope">选择修改范围</button>
              <button v-show="keys.length" :class="step==='direction'?'secondary':'primary'" data-direct :disabled="locked || paused || !keys.length" @click="prepare()">
                {{generateLabel}}<ArrowRight v-if="step!=='direction'"/>
              </button>
            </div>
          </template>
        </div>
      </div>
    </fieldset>
    <dialog ref="compareDialog" class="choice" aria-label="对照填入前文字" @cancel.stop>
      <h2>手稿已有新修改</h2>
      <p>保留现在的内容。需要时可从填入前的文字中复制。</p>
      <div v-for="item in prior?.items" :key="item.key"><b>{{labels[item.key]}}</b>
        <blockquote>{{item.text||'原为空白'}}</blockquote></div>
      <button autofocus @click="compareDialog?.close()">返回手稿</button>
    </dialog>
    <dialog ref="promptDialog" class="choice" aria-labelledby="choice-title" @cancel.stop>
      <h2 id="choice-title">{{prompt==='idea'?'用这句灵感建立角色？':'替换当前方向？'}}</h2>
      <template v-if="prompt==='idea'">
        <p>档案还是空的。以下文字将原样写入「基础资料」，未分类、仅本地。</p>
        <blockquote>{{m.idea}}</blockquote>
        <small>{{m.name.trim()?'':'姓名留空会保存为「未命名角色」。'}}方向和未填入的建议不会保存。</small>
      </template>
      <template v-else>
        <p>将用{{choices.map(k=>labels[k]).join('、')}}替换下方文字，包括手动修改。档案不变，不另计费。</p>
        <blockquote>{{m.focus}}</blockquote>
      </template>
      <div class="line">
        <button autofocus data-cancel-choice @click="promptDialog?.close()">{{prompt==='idea'?'继续编辑':'保留当前方向'}}</button>
        <button class="primary" data-confirm-choice :disabled="locked || !connected || prompt==='direction' && !choices.length"
          @click="confirmChoice">{{prompt==='idea'?'将灵感填入基础资料并保存':'确认替换方向'}}</button>
      </div>
    </dialog>
  </dialog>
</template>
<style scoped src="./people.css"></style>
<style scoped src="./creation.css"></style>

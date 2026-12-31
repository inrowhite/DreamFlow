<script setup lang="ts">
import {computed,nextTick,onBeforeUnmount,onMounted,ref,shallowRef,watch} from 'vue'
import {Clock3,Eye,RefreshCw,X} from '@lucide/vue'
import {api,changes,connected,connect} from './service'
import {activityActions,adoptSlots,canRead,intensity,period,person,stampTime,validSpeaker,
  visibleRounds,inProgress,roundState,type LifeRound,type LifeAction,type LifePreview,type LifeTab,type LifeView,
  type ModelChoice,type Slot} from './life'
import EditCopies from './EditCopies.vue'
import LifeRoutine from './LifeRoutine.vue'
import LifeEvents from './LifeEvents.vue'
import LifeSocial from './LifeSocial.vue'
import LifeAutomatic from './LifeAutomatic.vue'

const props=defineProps<{branch:string}>()
const emit=defineEmits<{close:[];clock:[id:string];room:[id:string];budget:[]}>()
const dialog=ref<HTMLDialogElement>(),panel=ref<HTMLElement>(),heading=ref<HTMLElement>()
const view=shallowRef<LifeView>(),viewer=ref('me'),selected=ref(''),tab=ref<LifeTab>('now')
const error=ref(''),notice=ref(''),busy=ref(false),loading=ref(false),stale=ref(false)
const models=shallowRef<ModelChoice[]>([]),catalogError=ref(false),composing=ref(false)
const preview=shallowRef<LifePreview>(),candidate=shallowRef<{stamp:string;actor:string;slots:Slot[]}>()
const approve=ref(false),cost=ref(false),draft=ref(false)
type Sending={id:string;branchId:string;roomId:string;speakerId:string}
const sending=shallowRef<Sending>(),missing=shallowRef<Sending>(),progress=shallowRef<LifeRound>()
const stopping=ref(false),uncertain=ref(false)
const editor=ref<{dirty:boolean;fields?:Record<string,string>}>(),abandon=shallowRef<()=>void>()
const author=computed(()=>viewer.value==='author' && view.value?.author===true)
const actor=computed(()=>author.value ? view.value?.actors.find(x=>x.id===selected.value) : undefined)
const ready=computed(()=>!!view.value && connected.value && !busy.value && !loading.value && !stale.value)
// 保存后的回读期间仍挂着旧编辑器。等新视图和表单一起换好，再允许离开。
const navBusy=computed(()=>busy.value || loading.value && !!view.value)
const rounds=computed(()=>author.value && view.value && connected.value && !stale.value && !loading.value
  ? visibleRounds(view.value):[])
const currentRounds=computed(()=>rounds.value.filter(inProgress))
const recentRounds=computed(()=>rounds.value.filter(r=>!inProgress(r)))
function sameRound(row:LifeRound,source:Sending){
  return row.id===source.id && row.actorId===source.speakerId && row.roomId===source.roomId && row.branchId===source.branchId
}
function titleOf(row:LifeRound){
  const data=view.value!
  const room=data.rooms.find(r=>r.id===row.roomId)!
  return [person(data,row.actorId),room.label+'（'+room.id.slice(0,6)+'）',row.background?'后台':'手动',row.id.slice(0,8)].join(' · ')
}
const tabs:Record<LifeTab,string>={now:'概览',automatic:'自动互动',schedule:'作息与状态',events:'事件与记忆',activity:'约定与活动',social:'尝试发言',settings:'偏好与用量'}
const available=computed(()=>(Object.keys(tabs) as LifeTab[]).filter(key=>
  author.value || key==='now' || key==='events' || key==='activity' && viewer.value!=='observer'))
const draftSlots=computed(()=>actor.value && candidate.value ? adoptSlots(actor.value.slots,candidate.value.slots) : [])
let serial=0,alive=true,queued=false,timer=0
function focus(){
  void nextTick(()=>{
    if(panel.value)panel.value.scrollTop=0
    heading.value?.focus({preventScroll:true})
  })
}
function revoke(){
  preview.value=candidate.value=undefined
  approve.value=cost.value=false
}
function leaving(next:()=>void){
  if(navBusy.value)return
  if(!editor.value?.dirty){next();return}
  abandon.value=next
  void nextTick(()=>dialog.value?.querySelector<HTMLButtonElement>('[data-life=keep]')?.focus())
}
function switchChoice(e:Event,original:string,change:(id:string)=>void){
  const input=e.target as HTMLSelectElement
  const id=input.value
  if(original===id)return
  input.value=original
  leaving(()=>change(id))
}
function discard(){
  const next=abandon.value
  abandon.value=undefined
  if(next)globalThis.window?.noteEdit?.(editOwner,null)
  next?.()
}
function close(){
  if(busy.value)return
  alive=false
  serial++
  revoke()
  dialog.value?.close()
  emit('close')
}
function cancel(){
  if(composing.value || busy.value)return
  if(abandon.value)abandon.value=undefined
  else if(preview.value || candidate.value){revoke();focus()}
  else leaving(close)
}
function clock(){
  if(busy.value)return
  close()
  emit('clock',props.branch)
}
function room(id:string){
  if(!ready.value || !view.value?.rooms.some(r=>r.id===id))return
  close()
  emit('room',id)
}
function budget(){
  if(!ready.value || !author.value)return
  close()
  emit('budget')
}
function automaticBusy(value:boolean){
  busy.value=value
  if(!value)drain()
}
function switchTab(key:LifeTab){
  if(!available.value.includes(key) || busy.value || tab.value===key)return
  leaving(()=>{
    tab.value=key
    draft.value=false
    notice.value=''
    if(panel.value)panel.value.scrollTop=0
  })
}
function identity(id:string){
  if(busy.value || viewer.value===id)return
  ++serial
  revoke()
  viewer.value=id
  view.value=undefined
  missing.value=undefined
  selected.value=notice.value=error.value=''
  models.value=[]
  tab.value='now'
  draft.value=stale.value=false
  void load()
}
function selectActor(id:string){
  if(!ready.value || !author.value || !view.value?.actors.some(a=>a.id===id))return
  revoke()
  draft.value=false
  selected.value=id
  notice.value=error.value=''
}
async function load(quiet=false,manual=false,afterWrite=false,savedNotice?:string){
  if(!alive || !connected.value)return
  if(busy.value || quiet && loading.value){queued=true;return}
  if(quiet && stale.value && !missing.value)return
  const ticket=++serial
  loading.value=!quiet
  try{
    const data:LifeView=await api('life/'+props.branch+'?viewer='+encodeURIComponent(viewer.value),undefined,AbortSignal.timeout(12000))
    if(ticket!==serial)return
    if(!canRead(data,props.branch,viewer.value))throw new Error()
    if(view.value && data.stamp!==view.value.stamp){
      if(candidate.value?.stamp!==data.stamp)revoke()
      if(!manual && !afterWrite && (draft.value || editor.value?.dirty)){
        stale.value=true
        error.value='分支已有新进展。请保留输入并重新读取，旧操作不会提交。'
        return
      }
      draft.value=false
    }
    if(!quiet && data.author){
      try{
        const rows:{id:string;spec:{name:string;models:{modelId:string}[]}}[]=await api('providers',undefined,AbortSignal.timeout(10000))
        if(ticket!==serial)return
        models.value=rows.flatMap(p=>p.spec.models.map(m=>({name:p.spec.name+' · '+m.modelId,target:{provider:p.id,model:m.modelId}})))
        catalogError.value=false
      }catch{
        if(ticket!==serial)return
        models.value=[]
        catalogError.value=true
      }
    }
    if(!data.actors.some(a=>a.id===selected.value))selected.value=data.actors[0]?.id ?? ''
    view.value=data
    if(savedNotice!==undefined)notice.value=savedNotice
    // 本地编号只用于核对失联操作的结果。停止权完全取自当前身份下的新视图。
    const found=missing.value && visibleRounds(data).find(r=>sameRound(r,missing.value!))
    if(found || manual){
      missing.value=undefined
      uncertain.value=false
      error.value=''
      notice.value=found?.notice ?? '已重新读取，请核对最新状态。'
    }
    stale.value=uncertain.value
    if(!quiet){
      if(!uncertain.value)error.value=''
    }
  }catch(e){
    if(ticket!==serial)return
    revoke()
    stale.value=true
    if(e instanceof Error && 'status' in e && [400,403,404].includes(Number(e.status))){
      view.value=undefined
      error.value=e.message
    }else error.value='未能核对当前分支或查看身份。请重新读取。'
  }finally{
    if(ticket===serial){
      loading.value=false
      drain()
    }
  }
}
let progressRead=0
async function readProgress(target:Sending){
  const turn=++progressRead
  try{
    const data:LifeView=await api('life/'+props.branch+'?viewer=author',undefined,AbortSignal.timeout(10000))
    if(!alive || turn!==progressRead || sending.value!==target || !connected.value || stopping.value)return
    progress.value=canRead(data,props.branch,'author')?visibleRounds(data).find(r=>sameRound(r,target)):undefined
  }catch{ /* 推送后补读失败仍可停止原请求。确认回执或重连时再核对。 */ }
}
function refresh(){
  if(!alive || !connected.value)return
  if(sending.value && !stopping.value)void readProgress(sending.value)
  if(busy.value || loading.value)queued=true
  else void load(true)
}
function drain(){if(queued){queued=false;refresh()}}
function failed(e:unknown,write:boolean){
  revoke()
  notice.value=''
  if(e instanceof Error && 'status' in e && [400,403,404,409].includes(Number(e.status))){
    error.value=e.message
    if(Number(e.status)!==400 || /变化|失效|重新核对/.test(e.message))stale.value=true
  }else{
    uncertain.value=write
    stale.value=true
    error.value=write?'结果尚未确认，请先核对最新状态和账本。不会自动重发。':'预览暂不可用，请重新读取。'
  }
}
// 同一次确认和停止可能交错返回。开始停止后，原请求的回包不再决定界面状态或导航。
async function stopRound(interrupt=false,id?:string){
  const row=id && ready.value && !preview.value && !candidate.value
    ? rounds.value.find(r=>r.id===id && r.canStop):undefined
  const round=id===undefined ? sending.value : row && {id:row.id,branchId:row.branchId,roomId:row.roomId,speakerId:row.actorId}
  if(!round || !row && !busy.value || stopping.value || !connected.value || !alive || !author.value ||
    round.branchId!==props.branch || !view.value?.rooms.some(r=>r.id===round.roomId))return
  const ticket=++serial
  if(row){
    busy.value=true
    sending.value=round
    progress.value=row
  }
  stopping.value=true
  error.value=notice.value=''
  try{
    const result=await api('life/stop',{id:round.id,branchId:round.branchId},AbortSignal.timeout(15000))
    if(ticket!==serial)return
    if(!connected.value || sending.value!==round || round.branchId!==props.branch || !author.value ||
      typeof result?.notice!=='string' || !result.notice.trim())throw new Error()
    sending.value=undefined
    stopping.value=busy.value=false
    notice.value=result.notice
    if(interrupt){
      close()
      emit('room',round.roomId)
    }else await load(false,false,true)
  }catch{
    if(ticket!==serial)return
    missing.value=round
    notice.value=''
    error.value='停止结果尚未确认。请先核对会话和账本，不会自动重试。'
    uncertain.value=stale.value=true
  }finally{
    if(ticket===serial){
      sending.value=undefined
      stopping.value=busy.value=false
      drain()
    }
  }
}
async function change(kind:'event'|'edit'|'preview'|'confirm',command:LifeAction){
  const base=view.value
  if(!base || !ready.value)return
  const personal=viewer.value==='me' && kind==='event' && activityActions.includes(command.action)
  if(!author.value && !personal)return
  if(kind==='confirm' && (!preview.value?.id || !approve.value || preview.value.needsConfirmation && !cost.value))return
  if(kind!=='confirm' && preview.value)return
  const payload={branchId:props.branch,stamp:base.stamp}
  const body=kind==='event'?{...payload,viewer:viewer.value,command}:kind==='confirm'
    ? {id:preview.value!.id,approve:true,confirmCost:cost.value} : {...command,...payload}
  busy.value=true
  error.value=notice.value=''
  const ticket=++serial
  const quote=preview.value
  progress.value=undefined
  if(kind==='confirm' && quote?.id && quote.roomId && quote.speakerId)
    sending.value={id:quote.id,branchId:base.branchId,roomId:quote.roomId,speakerId:quote.speakerId}
  revoke()
  try{
    const answer=await api('life/'+kind,body,AbortSignal.timeout(kind==='confirm'?120000:15000))
    if(ticket!==serial)return
    if(!answer || typeof answer.notice!=='string')throw new Error()
    if(kind==='confirm' && answer.round && (!sending.value || !sameRound(answer.round,sending.value) ||
      typeof answer.round.notice!=='string' || inProgress(answer.round)))throw new Error()
    const saved=kind==='edit' || kind==='event'
    if(!saved)notice.value=kind==='confirm' && answer.round ? answer.round.notice : answer.notice
    sending.value=undefined
    if(kind==='preview'){
      if(answer.id){
        if(command.online!==answer.online || !Array.isArray(answer.messages) || typeof answer.estimate!=='number' ||
          !answer.service || !answer.model || command.action==='speak' && !validSpeaker(base,command,answer))throw new Error()
        preview.value=answer
        focus()
      }
      return
    }
    draft.value=false
    if(saved)globalThis.window?.noteEdit?.(editOwner,null)
    if(kind==='confirm' && answer.slots?.length && answer.stamp){
      candidate.value={actor:selected.value,slots:answer.slots,stamp:answer.stamp}
      focus()
    }
    busy.value=false
    await load(false,false,true,saved?answer.notice:undefined)
    if(candidate.value && candidate.value.stamp!==view.value?.stamp){
      revoke()
      error.value='作息来源已变化，未写入候选。'
    }
  }catch(e){
    if(ticket===serial){
      failed(e,kind!=='preview')
      if(sending.value && uncertain.value)missing.value=sending.value
    }
  }
  finally{
    if(ticket===serial){
      sending.value=undefined
      busy.value=false
      if(missing.value && connected.value)void load()
      else drain()
    }
  }
}
function edit(command:LifeAction){return change('edit',command)}
function event(command:LifeAction){return change('event',command)}
function plan(command:LifeAction){return change('preview',command)}
function confirm(){return change('confirm',{action:'confirm'})}
function adopt(){
  const proposal=candidate.value
  if(!proposal || !ready.value || !actor.value || proposal.stamp!==view.value?.stamp || proposal.actor!==actor.value.id)return
  return edit({action:'slots',actorId:actor.value.id,slots:draftSlots.value})
}
watch(connected,ok=>{
  ++serial
  revoke()
  loading.value=false
  stale.value=true
  if(!ok){
    if(busy.value)uncertain.value=true
    if(sending.value)missing.value=sending.value
    error.value=busy.value?'连接已断开，结果未知。请核对状态和账本，不会自动重发。':'连接已断开，恢复后请核对分支。'
    notice.value=''
    sending.value=undefined
    stopping.value=busy.value=false
  }else void load()
})
const signals=['life','clock','archive','chat']
onMounted(()=>{
  dialog.value?.showModal()
  focus()
  for(const key of signals)changes.on(key,refresh)
  timer=window.setInterval(()=>{
    if(!document.hidden && view.value && !loading.value && !busy.value && !draft.value &&
      !preview.value && !candidate.value && (tab.value==='now' || currentRounds.value.length || missing.value))void load(true)
  },10000)
  void load()
})
onBeforeUnmount(()=>{
  window.clearInterval(timer)
  alive=false
  ++serial
  for(const key of signals)changes.off(key,refresh)
})
const editOwner={}
const draftActor=computed(()=>viewer.value==='me'?view.value?.userId:tab.value==='settings'?null:selected.value)
watch(()=>editor.value && {dirty:editor.value.dirty,fields:editor.value.fields},entry=>{
  // 失联或重建销毁组件不代表已保存。只有原面板的成功写入、撤销或明确放弃才清除。
  if(!entry)return
  if(!entry.dirty){globalThis.window?.noteEdit?.(editOwner,null);return}
  globalThis.window?.noteEdit?.(editOwner,{branch:props.branch,actor:draftActor.value??null,
    viewer:viewer.value,kind:tab.value,fields:entry.fields??{}})
},{flush:'sync'})
defineExpose({cancel})
</script>

<template>
  <dialog ref="dialog" class="life-panel" data-life="dialog" aria-labelledby="life-title"
    @cancel.prevent="cancel" @compositionstart="composing=true" @compositionend="composing=false">
    <div class="life-bar">
      <h2 id="life-title" ref="heading" tabindex="-1">分支生活</h2>
      <span v-if="view" class="life-name" :title="view.world+' / '+view.branch">{{view.world}} / {{view.branch}}</span>
      <label v-if="!preview && !candidate" class="life-viewer" :class="{privileged:author}">
        <Eye/>查看身份
        <select data-life="viewer" :value="viewer" :disabled="busy || loading || !!abandon" @change="switchChoice($event,viewer,identity)">
          <option value="me">本人</option>
          <option value="observer">旁观 · 只读</option>
          <option value="author">作者管理</option>
          <template v-if="viewer!=='observer'">
            <option v-for="a in view?.actors" :key="a.id" :value="a.id">{{view && person(view,a.id)}}</option>
          </template>
        </select>
      </label>
      <button aria-label="关闭分支生活" data-life="close" :disabled="navBusy" @click="leaving(close)"><X/></button>
    </div>
    <template v-if="view && !preview && !candidate">
      <div class="life-tabs">
        <button v-for="key in available" :key="key" :data-life-tab="key" :aria-pressed="tab===key"
          :disabled="navBusy || !!abandon" @click="switchTab(key)">{{tabs[key]}}</button>
      </div>
      <div class="life-context">
        <label v-if="author && view.actors.length && tab!=='settings' && tab!=='automatic'">人物
          <select data-life="actor" :value="selected" :disabled="!ready || !!abandon" @change="switchChoice($event,selected,selectActor)">
            <option v-for="a in view.actors" :key="a.id" :value="a.id">{{person(view,a.id)}}</option>
          </select>
        </label>
        <span v-if="author" class="privileged">作者可见 · 不自动传给角色</span>
        <span v-else-if="viewer==='observer'">旁观 · 仅可阅读已向本人转述的公开片段</span>
        <span v-else>{{viewer==='me'?'本人':person(view,viewer)}}所知 · 切换查看身份不会改变知情范围</span>
        <time>{{stampTime(view.story)}}{{view.paused?' · 已暂停':''}}</time>
      </div>
    </template>
    <div ref="panel" class="life-body">
      <EditCopies v-if="view && !stale && !preview && !candidate && (author || viewer==='me') &&
        ['schedule','events','activity','settings'].includes(tab)" :branch="props.branch" :actor="draftActor??null"
        :viewer="viewer" :kind="tab"/>
      <template v-if="sending && view">
        <h3>{{stopping?'正在核对本轮停止结果':'正在等待生活发言'}}</h3>
        <p>{{person(view,sending.speakerId)}} · {{view.rooms.find(r=>r.id===sending?.roomId)?.label}}</p>
        <p v-if="progress" role="status" data-life="delivery">{{progress.notice}}</p>
        <p>停止只取消本轮尚未送达的消息。已送达的内容和已产生的费用保留。去会话插话会先停止本轮，再打开原会话。</p>
      </template>
      <template v-else-if="preview">
        <h3>核对本次{{preview.online?'在线请求':'本地模拟'}}</h3>
        <p v-if="preview.speakerId && view" data-life="speaker">发言人 · {{person(view,preview.speakerId)}}</p>
        <p>{{preview.service}} · {{preview.model}}<br>{{preview.address}}</p>
        <p>预计输入 {{preview.input}} Token，最多输出 {{preview.output}} Token。预计预留 {{preview.estimate}} {{preview.currency}}。</p>
        <p v-if="preview.roomId">目标会话 · {{view?.rooms.find(r=>r.id===preview?.roomId)?.label}}</p>
        <p v-if="preview.speakerId" data-life="contract">本轮最多 {{preview.maxLines}} 条，可以保持沉默。发送前仍会逐条核对权限和剩余额度。</p>
        <p :class="{privileged:preview.online}">{{preview.online?'确认后会发给所列服务，可能产生实际费用。':'仅记模拟账，不发送至在线服务。'}}</p>
        <details open><summary>本次请求原文</summary>
          <pre v-for="(m,i) in preview.messages" :key="i">{{m.role}}　{{m.content}}</pre>
        </details>
        <label class="life-check"><input type="checkbox" data-life="approve" v-model="approve">我已核对接收方和内容，仅批准本次{{preview.online?'外发':'模拟'}}</label>
        <label v-if="preview.needsConfirmation" class="life-check">
          <input type="checkbox" data-life="cost" v-model="cost">超过单次提醒值，同意本次预计费用
        </label>
      </template>
      <template v-else-if="candidate && actor">
        <h3>{{actor.name}} · 核对作息候选</h3>
        <p>采纳后替换工作日和休息日模板。已保存的指定日期和临时安排不变。</p>
        <div class="life-pair">
          <div><h4>已有安排</h4><p v-if="!actor.slots.length">暂无安排</p>
            <p v-for="s in actor.slots" :key="s.id">{{period(s)}}<br>{{s.activity}} · {{s.place}} · 忙碌度{{intensity[s.busy]}}</p>
          </div>
          <div><h4>采纳后</h4>
            <p v-for="s in draftSlots" :key="s.id">{{period(s)}}<br>{{s.activity}} · {{s.place}} · 忙碌度{{intensity[s.busy]}}</p>
          </div>
        </div>
      </template>
      <template v-else-if="view">
        <div v-if="author && (tab==='now' || tab==='social') && rounds.length" class="life-rounds">
          <div v-for="r in currentRounds" :key="r.id" :data-life-round="r.id" :data-delivered="r.delivered">
            <strong>{{roundState(r)}} · {{titleOf(r)}}</strong>
            <p>{{r.notice}}</p>
            <div v-if="r.canStop" class="life-row">
              <button data-life="round-stop" :disabled="!ready" @click="stopRound(false,r.id)">停止本轮</button>
              <button data-life="round-interrupt" :disabled="!ready" @click="stopRound(true,r.id)">去会话插话</button>
            </div>
          </div>
          <details v-if="recentRounds.length">
            <summary>最近发言 · {{roundState(recentRounds[0])}} · 已送达 {{recentRounds[0].delivered}} 条</summary>
            <article v-for="r in recentRounds" :key="r.id" :data-life-ended="r.id" :data-delivered="r.delivered" :data-state="r.state">
              <strong>{{roundState(r)}} · {{titleOf(r)}}</strong>
              <p :class="{privileged:r.pending}">{{r.notice}}</p>
            </article>
          </details>
        </div>
        <LifeAutomatic v-if="author && tab==='automatic'" :view="view" :enabled="!stale && !loading"
          @busy="automaticBusy" @budget="budget" @tab="switchTab" @room="room"/>
        <fieldset v-else class="life-fields" :disabled="!ready || !!abandon" :key="viewer+'/'+view.stamp" @input="draft=tab!=='social'">
          <div v-if="tab==='now'">
            <h3>{{author?'人物近况':'最近的见闻'}}</h3>
            <p v-if="author && !view.actors.length">还没有人物。请到角色页为这条生活分支添加人物。</p>
            <template v-if="author">
              <article v-for="a in view.actors" :key="a.id">
                <h4>{{person(view,a.id)}}　<small>{{a.environment}}</small></h4>
                <p>{{a.now.activity || '暂无安排'}} · {{a.now.place || '地点未定'}} · 忙碌度{{intensity[a.now.busy]}}
                  {{a.now.mood?' · '+a.now.mood:''}}</p>
                <p v-if="a.profile.ongoing">持续事项 · {{a.profile.ongoing}}</p>
              </article>
              <button data-life="check" @click="edit({action:'check'})">检查到期安排</button>
            </template>
            <template v-else>
              <p v-if="!view.events.items.length">当前没有可见记录。</p>
              <article v-for="item in view.events.items.slice(0,5)" :key="item.id">
                <time>{{stampTime(item.story)}}</time><p>{{item.text}}</p>
              </article>
              <p v-if="viewer!=='observer'" class="life-hint">查看作息、模拟事件或尝试发言，请在上方选择「作者管理」。</p>
            </template>
            <p v-if="viewer!=='observer'">当前身份待办 {{view.pending}} 项。自动互动由作者单独授权，时钟和会话免打扰分别设置。</p>
          </div>
          <LifeRoutine v-else-if="tab==='schedule' && actor" ref="editor" :key="actor.id" :actor="actor" :paused="view.paused"
            :story="view.story" :models="models" @edit="edit" @plan="plan"/>
          <LifeEvents v-else-if="tab==='events' || tab==='activity'" ref="editor" :key="tab+selected" :view="view"
            :viewer="viewer" :actor="actor" :activity="tab==='activity'" @event="event"/>
          <LifeSocial v-else-if="tab==='settings' || tab==='social' && actor" ref="editor" :key="tab+selected"
            :view="view" :settings="tab==='settings'" :actor="actor" :models="models" @edit="edit" @plan="plan" @room="room"/>
          <p v-else>请先为这条分支添加人物。</p>
          <p v-if="catalogError && author" role="alert">未能读取模型目录。请刷新后再设置模型。</p>
        </fieldset>
      </template>
      <p v-else-if="loading">正在核对分支与身份…</p>
      <p v-else>请在时钟面板中确认这条生活分支已设为后台，再打开分支生活。</p>
    </div>
    <div class="life-end">
      <p v-if="abandon" role="alert">当前输入尚未保存。确认放弃后再离开。</p>
      <p v-else-if="error" role="alert" data-life="error">{{error}}</p>
      <p v-else data-life="status" role="status">{{busy?'正在处理…':notice}}</p>
      <template v-if="abandon">
        <button data-life="keep" @click="abandon=undefined">继续编辑</button>
        <button data-life="discard" @click="discard">放弃输入并继续</button>
      </template>
      <button v-else-if="!connected" @click="connect">重新连接</button>
      <template v-else-if="sending">
        <button data-life="stop" :disabled="stopping" @click="stopRound()">停止本轮</button>
        <button data-life="interrupt" class="primary" :disabled="stopping" @click="stopRound(true)">去会话插话</button>
      </template>
      <template v-else-if="preview || candidate">
        <button data-life="cancel" @click="cancel" :disabled="busy">取消</button>
        <button v-if="preview" class="primary" data-life="confirm" @click="confirm"
          :disabled="!ready || !approve || preview.needsConfirmation && !cost">{{preview.online?'确认外发':'确认模拟'}}</button>
        <button v-else class="primary" data-life="adopt" @click="adopt" :disabled="!ready">采纳作息</button>
      </template>
      <template v-else>
        <button data-life="retry" :disabled="busy || loading" @click="leaving(()=>load(false,true))"><RefreshCw/>{{error || stale?'重新核对':'刷新'}}</button>
        <button v-if="viewer!=='observer'" data-life="clock" :disabled="navBusy" @click="leaving(clock)"><Clock3/>分支时钟</button>
      </template>
    </div>
  </dialog>
</template>
<style src="./life.css"></style>

<script setup lang="ts">
import {computed,nextTick,onBeforeUnmount,onMounted,ref,watch} from 'vue'
import {BellOff,Pin,SlidersHorizontal,ArrowDown,ChevronUp,Feather,MessagesSquare,PanelLeft,PanelRight,Plus,Search,SendHorizontal,Square,UserRound,X,NotebookPen} from '@lucide/vue'
import {api,changes,connect,connected,connection} from './service'
import {combine,sendKey,visibleRooms,performanceParts,type Display,type Line,type Room,type Page,type Progress,type Usage} from './chat'
import {flushDrafts,journal,remember,savedPosition,restoreDraft,save,session} from './chatDrafts'
import {cancelCost,checkSend,pendingCopy,submit} from './chatSend'
import ChatRequest from './ChatRequest.vue'
import ChatRevisions from './ChatRevisions.vue'
import ZoomImage from './ZoomImage.vue'
import './chat.css'

const props=defineProps<{target:string}>()
const emit=defineEmits<{people:[];notes:[];settings:[];mode:[online:boolean]}>()
const online=ref(false),previewId=ref<string>(),retry=ref<Progress>(),usage=ref<Usage>()
const revisions=ref<InstanceType<typeof ChatRevisions>>()
const request=ref<InstanceType<typeof ChatRequest>>()
watch(online,value=>emit('mode',value))
const modeByRoom=new Set<string>()
const pendingMode=ref(false)
async function switchMode(){
  const d=draft.value,r=room.value
  if(!d || !r || pendingMode.value || d.sending || d.busy || d.held || composing)return
  const seq=ticket
  pendingMode.value=true
  try{
    if(!await save(d) || seq!==ticket)return
    const page:Page=await api('chat/'+r.id)
    if(seq!==ticket || d.dirty || d.sending)return
    online.value=!online.value
    if(online.value)modeByRoom.add(r.id);else modeByRoom.delete(r.id)
    retry.value=undefined
    previewId.value=undefined
    draft.value=restoreDraft(online.value?page.onlineInput:page.input)
    await nextTick()
    grow()
    if(draft.value)editor.value?.setSelectionRange(draft.value.caret,draft.value.caret)
  }catch{if(seq===ticket)notice.value='切换模式失败，请重试。'}
  finally{pendingMode.value=false}
}
const rooms=ref<Room[]>([]),room=ref<Room>(),lines=ref<Line[]>([]),progress=ref<Progress|null>()
const draft=ref<ReturnType<typeof restoreDraft>>(), query=ref(''), search=ref<HTMLInputElement>()
const shown=computed(()=>visibleRooms(rooms.value,query.value))
const box=ref<HTMLDivElement>(),editor=ref<HTMLTextAreaElement>(),root=ref<HTMLDivElement>()
const older=ref(false),newer=ref(false),pinned=ref(true),working=ref(false),ready=ref(false),notice=ref(''),enter=ref(false)
const settings=ref<HTMLDialogElement>(),display=ref<Display>(),saving=ref(false),previous=ref<Line[]>(),moreRetired=ref(false)
const settingsError=ref('')
function configure(){
  if(!room.value)return
  display.value={...room.value.display}
  previous.value=undefined
  settingsError.value=''
  settings.value?.showModal()
}
async function retired(){
  if(!room.value || saving.value)return
  saving.value=true
  const seq=ticket
  try{
    const before=previous.value?.at(-1)?.sequence
    const items:Line[]=await api('chat/'+room.value.id+'/retired'+(before?'?before='+before:''))
    if(seq===ticket){previous.value=[...previous.value??[],...items];moreRetired.value=items.length===20}
  }catch{if(seq===ticket)settingsError.value='暂时无法读取已停用记录。'}
  finally{saving.value=false}
}
async function applyDisplay(){
  if(!room.value || !display.value || saving.value)return
  const r=room.value,seq=ticket
  saving.value=true
  try{
    await api('chat/display',{conversationId:r.id,display:display.value})
    if(seq!==ticket)return
    settings.value?.close()
    const node=box.value,stick=pinned.value
    const first=node && [...node.querySelectorAll<HTMLElement>('[data-sequence]')].find(m=>m.getBoundingClientRect().bottom>node.getBoundingClientRect().top)
    const offset=first?.getBoundingClientRect().top??0
    room.value.display=display.value
    await nextTick()
    if(stick)bottom()
    else if(node && first)node.scrollTop+=first.getBoundingClientRect().top-offset
    void refresh()
  }catch{if(seq===ticket)settingsError.value='会话设置未确认，请重试。'}
  finally{saving.value=false}
}
const list=ref(false),portrait=ref(false),hide=ref(false),stopping=ref(false)
const waiting=computed(()=>progress.value?.state==='waiting')
const storage={save,journal}
type Copy={id:string;time:string;texts:{session?:string;text:string;pending?:string;held?:string};result?:string;checking?:boolean}
const copies=ref<Copy[]>([])
async function checkCopy(copy:Copy){
  const cmd=room.value && pendingCopy(room.value.id,copy.texts.pending)
  if(!cmd || copy.checking || !connected.value)return
  copy.checking=true
  const {state}=await checkSend(api,cmd)
  copy.checking=false
  copy.result=state==='committed'?'已确认发送成功。':state==='rejected'?'原操作与保存的记录不一致。':'结果仍未知，未重新发送。'
  if(state==='committed')void refresh()
}
async function discardCopy(id:string){
  const seq=ticket
  try{
    await api('chat/'+room.value!.id+'/copies/'+id+'/discard',{})
    if(ticket===seq)copies.value=copies.value.filter(c=>c.id!==id)
  }catch{if(ticket===seq)notice.value='移除失败，请重试。'}
}
const issue=ref('')
let ticket=0,selected='',alive=true,loading:number|undefined,again=false,timer=0,scrollTimer=0,poll=0,composing=false,settling=false
const short=(id:string)=>id.slice(0,6)
const time=(value:string)=>new Date(value).toLocaleTimeString('zh-CN',{hour:'2-digit',minute:'2-digit',hour12:false})
const date=(value:string)=>new Date(value).toLocaleDateString('zh-CN',{month:'numeric',day:'numeric'})
const stamp=(value:string)=>new Date(value).toDateString()===new Date().toDateString()?time(value):date(value)
const separated=(i:number)=>!i || new Date(lines.value[i].time).getTime()-new Date(lines.value[i-1].time).getTime()>300000 ||
  date(lines.value[i].time)!==date(lines.value[i-1].time)
let reading=false
async function markRead(){
  const r=room.value
  if(!r?.unread || !pinned.value || newer.value || !connected.value || reading || !alive ||
    document.hidden || list.value || lines.value.at(-1)?.sequence!==r.visibleLast)return
  reading=true
  try{
    await api('chat/read',{conversationId:r.id,sequence:r.visibleLast})
    if(room.value===r)r.unread=0
    void refresh()
  }catch{ /* 下次进入或同步时再确认 */ }
  finally{reading=false}
}
function position(){
  const node=box.value,r=room.value
  if(!node || !r || settling || !lines.value.length)return
  const top=node.getBoundingClientRect().top
  const first=[...node.querySelectorAll<HTMLElement>('[data-sequence]')].find(m=>m.getBoundingClientRect().bottom>top)
  const atEnd=!newer.value && node.scrollHeight-node.scrollTop-node.clientHeight<36
  if(atEnd)void markRead()
  void remember(r.id,Number(first?.dataset.sequence??0),atEnd)
}
let observedWidth=0,observedHeight=0
const observer=new ResizeObserver(()=>{
  if(!box.value)return
  observedWidth=box.value.clientWidth
  observedHeight=box.value.clientHeight
  if(pinned.value && !settling)bottom()
})
watch(box,(node,old)=>{if(old)observer.unobserve(old);if(node)observer.observe(node)})
function toggleArt(){
  if((root.value?.clientWidth??0)>1120){hide.value=!hide.value;portrait.value=false}
  else portrait.value=!portrait.value
  list.value=false
}
function scrolled(){
  const el=box.value
  if(!el || settling)return
  // 缩放重排可能先触发 scroll，等 ResizeObserver 按原跟随状态定位。
  if(pinned.value && (el.clientWidth!==observedWidth || el.clientHeight!==observedHeight))return
  pinned.value=!newer.value && el.scrollHeight-el.scrollTop-el.clientHeight<36
  clearTimeout(scrollTimer)
  scrollTimer=window.setTimeout(position,250)
}
function bottom(){
  if(box.value)box.value.scrollTop=box.value.scrollHeight
  pinned.value=!newer.value
}
function grow(){
  const el=editor.value
  if(!el)return
  el.style.height='auto'
  el.style.height=el.scrollHeight+2+'px'
  if(pinned.value)bottom()
}
function input(){
  if(!draft.value || !editor.value)return
  const d=draft.value
  d.text=editor.value.value
  d.caret=editor.value.selectionStart
  d.dirty=true
  journal(d)
  clearTimeout(timer)
  timer=window.setTimeout(()=>void save(d),230)
  grow()
}
function caret(){
  if(!editor.value || !draft.value || draft.value.caret===editor.value.selectionStart)return
  draft.value.caret=editor.value.selectionStart
  draft.value.dirty=true
  const d=draft.value
  journal(d)
  clearTimeout(timer)
  timer=window.setTimeout(()=>void save(d),300)
}
function leave(){
  clearTimeout(timer)
  clearTimeout(scrollTimer)
  position()
  if(draft.value)void save(draft.value)
}
async function choose(id:string,latest=false,reload=false){
  list.value=false
  portrait.value=false
  if(id===room.value?.id && !latest && !reload)return
  leave()
  const seq=++ticket
  selected=id
  working.value=true
  settling=true
  online.value=modeByRoom.has(id);retry.value=undefined;previewId.value=undefined;usage.value=undefined
  room.value=undefined
  draft.value=undefined
  progress.value=null
  lines.value=[]
  copies.value=[]
  notice.value=''
  issue.value=''
  composing=false
  try{
    // 快速切回时，等待前一次离开提交的阅读位置。
    await savedPosition()
    if(seq!==ticket)return
    let [page,recovery]:[Page,typeof copies.value]=await Promise.all([api('chat/'+id),api('chat/'+id+'/copies')])
    if(seq!==ticket)return
    const mark=latest || page.input.alignEnd?0:page.input.anchor
    if(mark && page.items.length && mark<page.items[0].sequence)page=await api('chat/'+id+'?before='+(mark+26))
    if(seq!==ticket)return
    if(page.room.id!==id || page.input.conversationId!==id)throw new Error()
    room.value=page.room
    older.value=page.more
    newer.value=!!mark && (page.items.at(-1)?.sequence??0)<(page.room.visibleLast??page.room.last)
    pinned.value=!mark
    lines.value=page.items
    progress.value=connected.value?page.progress:null
    if(!page.items.length && mark){await choose(id,true);return}
    usage.value=page.usage
    const local=draft.value=restoreDraft(online.value?page.onlineInput:page.input)
    copies.value=recovery.filter(c=>c.texts.session!==session && (c.texts.pending || c.texts.held || c.texts.text!==local.text))
    await nextTick()
    if(seq!==ticket)return
    grow()
    const anchor=mark && (lines.value.find(m=>m.sequence>=mark)??lines.value.at(-1))?.sequence
    const target=anchor && box.value?.querySelector<HTMLElement>('[data-sequence="'+anchor+'"]')
    if(target && box.value)box.value.scrollTop+=target.getBoundingClientRect().top-box.value.getBoundingClientRect().top
    else bottom()
    editor.value?.setSelectionRange(local.caret,local.caret)
    settling=false
    void remember(id,anchor??0,pinned.value)
    void markRead()
  }catch{if(seq===ticket)issue.value='会话加载失败，请重试。'}
  finally{
    if(seq===ticket){
      working.value=false
      settling=false
      // 加载期间的通知可能已合并，完成定位后始终补取当前会话。
      if(room.value || again)void refresh()
    }
  }
}

async function refresh(){
  if(!alive || !connected.value)return
  if(working.value || loading===ticket){again=true;return}
  again=false
  const seq=loading=ticket
  try{
    const data=await api('chat/list')
    if(seq!==ticket || !connected.value)return
    rooms.value=data.items
    if(!ready.value || !room.value && selected){
      enter.value=data.enter
      const initial=selected||props.target||data.last
      ready.value=true
      const id=rooms.value.find(r=>r.id===initial)?.id??rooms.value[0]?.id
      if(id)await choose(id)
      else{list.value=true;selected='';issue.value=''}
      return
    }
    const r=room.value
    if(!r || working.value)return
    const page:Page=await api('chat/'+r.id)
    if(seq!==ticket || !connected.value || page.room.id!==r.id || page.input.conversationId!==r.id)return
    if(page.room.history<r.history || (page.room.history===r.history && page.room.last<r.last))return
    if(page.room.history!==r.history){await choose(r.id,pinned.value,true);return}
    const stick=pinned.value
    if(!newer.value){
      const end=lines.value.at(-1)?.sequence??0
      if(end && page.items.length && page.items[0].sequence>end+1){
        if(stick){await choose(r.id,true);return}
        newer.value=true
      }else lines.value=combine(lines.value,page,r)
    }
    room.value=page.room
    progress.value=page.progress
    usage.value=page.usage
    const updated=online.value?page.onlineInput:page.input
    if(!composing && draft.value && updated.revision>draft.value.revision)draft.value=restoreDraft(updated)
    if(retry.value && (retry.value.rewrite?retry.value.rewrite.last!==page.room.last:retry.value.id!==page.progress?.id))retry.value=undefined
    issue.value=''
    if(stick){await nextTick();if(seq===ticket && pinned.value){bottom();void markRead()}}
  }catch{if(seq===ticket){issue.value='暂时无法同步会话，请重试。';progress.value=null}}
  finally{
    if(loading===seq){
      loading=undefined
      if(again && !working.value)void refresh()
    }
  }
}
async function pageBy(back:boolean){
  const r=room.value,el=box.value
  if(!r || !el || working.value)return
  const seq=++ticket
  const cursor=back?'before='+lines.value[0].sequence:'after='+lines.value.at(-1)!.sequence
  working.value=true
  try{
    const page:Page=await api('chat/'+r.id+'?'+cursor)
    if(seq!==ticket || page.room.id!==r.id)return
    if(page.room.history!==r.history){await choose(r.id,pinned.value,true);return}
    const anchor=el.querySelector<HTMLElement>('[data-sequence]')
    const y=anchor?.getBoundingClientRect().top??0
    lines.value=combine(lines.value,page,r)
    if(back)older.value=page.more
    else newer.value=page.more
    await nextTick()
    if(seq===ticket && back && anchor)el.scrollTop+=anchor.getBoundingClientRect().top-y
  }catch{if(seq===ticket)notice.value='历史加载失败，请重试。'}
  finally{if(seq===ticket){working.value=false;void refresh()}}
}
async function send(action?:Progress|'resend'|'confirm'|'withdraw'){
  const d=draft.value,r=room.value
  if(!r || !d || r.archived || d.busy || composing || !connected.value || d.held)return
  if(typeof action==='object' && !action.canRetry)return
  if(typeof action==='object' && online.value){retry.value=action;return}
  if(online.value && !d.sending && (!previewId.value || d.dirty))return
  notice.value=''
  const seq=ticket
  const pending=submit(d,action??(d.sending?'check':retry.value??'send'),api,storage,previewId.value)
  await nextTick()
  if(seq===ticket){grow();editor.value?.focus()}
  const committed=await pending
  if(seq===ticket && committed && online.value){retry.value=undefined;request.value?.sent()}
  void refresh()
  await nextTick()
  if(seq===ticket)grow()
}
async function generate(intent:Progress){
  if(!online.value){await send(intent);return}
  retry.value=intent
  await nextTick()
  request.value?.open()
}
async function stop(){
  if(!room.value || !progress.value || stopping.value)return
  stopping.value=true
  const seq=ticket
  try{await api('chat/stop',{conversationId:room.value.id,turnId:progress.value.id})}
  catch{if(seq===ticket)notice.value='停止结果未确认，请核对会话。'}
  finally{stopping.value=false;void refresh()}
}
function key(e:KeyboardEvent){
  if(!retry.value?.rewrite && sendKey(e,enter.value,composing)){e.preventDefault();void send()}
}
async function shortcut(){
  try{enter.value=await api('chat/shortcut',!enter.value)}
  catch{notice.value='发送键设置失败，请重试。'}
}
function keys(e:KeyboardEvent){
  if(e.isComposing || document.querySelector('dialog[open]'))return
  if(e.key==='Escape'){list.value=false;portrait.value=false}
  if(e.ctrlKey && e.key.toLowerCase()==='f'){
    e.stopImmediatePropagation()
    e.preventDefault()
    list.value=true
    void nextTick(()=>search.value?.focus())
  }
}
watch(connected,value=>{if(value)void refresh();else progress.value=null})
onMounted(()=>{
  document.addEventListener('visibilitychange',markRead)
  changes.on('chat',refresh)
  window.addEventListener('keydown',keys,true)
  window.flushChat=async()=>{leave();return flushDrafts()}
  void refresh()
  poll=window.setInterval(()=>{if(connected.value && (waiting.value || issue.value))void refresh()},900)
})
onBeforeUnmount(()=>{
  observer.disconnect()
  leave()
  alive=false
  ticket++
  window.flushChat=flushDrafts
  clearInterval(poll)
  document.removeEventListener('visibilitychange',markRead)
  changes.off('chat',refresh)
  window.removeEventListener('keydown',keys,true)
})
</script>
<template>
  <div ref="root" class="private-chat" data-chat>
    <button class="shade" v-if="list && room || portrait" :class="{leftShade:list}" aria-label="收起面板" @click="list=portrait=false"></button>
    <div class="chat-list" :class="{opened:list || !room && ready && !issue && !working}">
      <div class="row list-title"><h1>私聊</h1><button title="从角色图鉴开始私聊" aria-label="选择角色" @click="$emit('people')"><Plus/></button>
        <button v-if="room" class="compact" aria-label="关闭列表" @click="list=false"><X/></button></div>
      <label class="chat-search"><Search/><input ref="search" type="search" v-model="query" aria-label="查找会话" placeholder="搜索称呼、世界或分支"></label>
      <div class="threads">
        <button v-for="item in shown" :key="item.id" :data-room="item.id" :aria-current="item.id===room?.id" @click="choose(item.id)">
          <span class="face"><img v-if="item.avatar" alt="" :src="'/api/images/'+item.avatar+'?small=true'"><UserRound v-else/></span>
          <span class="summary"><span class="row"><Pin v-if="item.display?.pinned" aria-label="已置顶"/><b>{{item.label}}</b><BellOff v-if="item.display?.muted" aria-label="免打扰"/>
            <span v-if="item.unread" class="badge-count" :class="{muted:item.display?.muted}" data-unread>{{item.unread}}</span><time v-if="item.time">{{stamp(item.time)}}</time></span>
            <small>{{item.world}} · {{item.branch}} · {{short(item.id)}}</small>
            <span class="preview">{{item.archived?'已归档':item.recentMode==='online'?'在线':'模拟'}} · {{item.recent || '还没有消息'}}</span></span>
        </button>
        <p v-if="!shown.length && ready">{{query?'未找到匹配的会话':'还没有私聊'}}</p>
      </div>
      <button class="new-chat" @click="$emit('people')"><MessagesSquare/>从角色图鉴开始</button>
    </div>
    <div class="conversation" v-if="room && draft" :key="room.id">
      <div class="row chat-title">
        <button class="compact" aria-label="会话列表" @click="list=true;portrait=false"><PanelLeft/></button>
        <div class="who"><h1 data-room-title>{{room.label}}</h1><small>{{room.world}} · {{room.branch}} · {{short(room.id)}}</small></div>
        <button class="demo-tag" :class="{live:online}" data-mode :disabled="pendingMode || !!draft.sending || !!draft.held || room.archived" @click="switchMode" title="切换本地模拟与在线私聊，两种模式的输入和历史不混用">{{online?'在线私聊':'本地模拟'}} ▾</button>
        <button aria-label="会话设置" title="排列、表现形式与会话管理" data-chat-settings @click="configure"><SlidersHorizontal/></button>
        <button aria-label="随手记" title="随手记" @click="$emit('notes')"><NotebookPen/></button>
        <button aria-label="显示或隐藏人物" data-toggle-art title="人物与立绘" @click="toggleArt"><PanelRight/></button>
      </div>
      <dialog ref="settings" class="chat-sheet" aria-label="会话设置">
        <header><h2>会话设置</h2><button aria-label="关闭会话设置" @click="settings?.close()"><X/></button></header>
        <div class="sheet-body" v-if="display">
          <div class="row switch-row"><span>消息排列</span>
            <button :aria-pressed="!display.left" @click="display.left=false">左右气泡</button>
            <button :aria-pressed="display.left" data-align-left @click="display.left=true">全部靠左</button></div>
          <div class="row switch-row"><span>表现形式</span>
            <button :aria-pressed="!display.immersive" @click="display.immersive=false">普通</button>
            <button data-immersive :aria-pressed="display.immersive" @click="display.immersive=true">沉浸式</button></div>
          <p>沉浸式会突出【场景】、（动作）和对白，保留原文和发言人。</p>
          <label class="row switch-row"><input type="checkbox" data-pin v-model="display.pinned">置顶本会话</label>
          <label class="row switch-row"><input type="checkbox" data-mute v-model="display.muted">免打扰 · 未读数静默显示，仍可主动发送</label>
          <button v-if="!previous" data-retired :disabled="saving" @click="retired">查看已停用的消息</button>
          <template v-else><h3>已停用 · 仅供回看</h3><p v-if="!previous.length">暂无已停用的消息。</p>
            <div v-for="line in previous" :key="line.id" class="retired"><small>{{line.label}} · {{stamp(line.time)}} · 第 {{line.version}} 版</small><div>{{line.text}}</div><button v-if="line.version>1" @click="revisions?.open(line,true)">回看各版</button></div>
            <button v-if="moreRetired" :disabled="saving" @click="retired">更早记录</button></template>
          <p v-if="settingsError" role="alert">{{settingsError}}</p>
        </div>
        <footer><button @click="settings?.close()">取消</button><button class="primary" data-apply-display :disabled="saving || !connected" @click="applyDisplay">保存设置</button></footer>
      </dialog>
      <div class="chat-scroll" :class="{left:room.display?.left,immersive:room.display?.immersive}" ref="box" tabindex="0" aria-label="私聊消息记录" @scroll="scrolled">
        <div class="transcript">
          <button class="history" v-if="older" data-older :disabled="working" @click="pageBy(true)"><ChevronUp/>更早消息</button>
          <div v-else class="start-note"><span>{{online?'在线私聊 · 模拟记录不发送':'本地模拟 · 不调用在线服务'}}</span></div>
          <div v-if="!lines.length" class="intro">
            <span class="face"><img v-if="room.avatar" alt="" :src="'/api/images/'+room.avatar+'?small=true'"><Feather v-else/></span>
            <h2>{{room.label}}</h2><p>从一句问候开始吧。</p><small>{{online?'先核对接收服务和资料范围，再发送。':'回复来自本地示例，不读取人物秘密。'}}</small>
          </div>
          <div v-for="(m,i) in lines" :key="m.id" :data-sequence="m.sequence">
            <div class="date" v-if="separated(i)">{{date(m.time)}}　{{time(m.time)}}</div>
            <div class="speech" :class="{mine:m.mine}">
              <span class="face"><img v-if="m.avatar" alt="" :src="'/api/images/'+m.avatar+'?small=true'"><UserRound v-else/></span>
              <div><small>{{m.label}} · {{m.mode==='online'?'在线':'模拟'}} <time>{{time(m.time)}}</time>
                <button class="message-tools" title="查看版本、重生成或删除" aria-label="消息与版本" data-message-tools :disabled="!connected" @click="revisions?.open(m)">{{m.version>1?'第 '+m.version+' 版 ':''}}•••</button></small>
                <div class="bubble" data-chat-message><template v-if="room.display?.immersive"><span v-for="(part,j) in performanceParts(m.text)" :key="j" :class="part.kind">{{part.value}}</span></template><template v-else>{{m.text}}</template></div></div>
            </div>
          </div>
          <button v-if="newer" class="history" :disabled="working" @click="pageBy(false)">继续阅读<ArrowDown/></button>
          <div v-else-if="progress" class="response" aria-live="polite">
            <div v-if="progress.text" class="bubble partial" data-chat-partial>{{progress.text}}</div>
            <div class="row" data-chat-state>{{progress.notice}} {{progress.charge==='pending'?(progress.mode==='online'?'在线用量待核对':'模拟用量待核对'):''}}
              <button v-if="!waiting && !room.archived && progress.canRetry && (progress.mode==='online')===online" data-chat-retry :disabled="draft.busy || !!draft.sending || !!draft.held || !connected" @click="send(progress)">{{online?'核对重试':'重试回复'}}</button>
            </div>
          </div>
        </div>
      </div>
      <ChatRevisions ref="revisions" :room="room" :progress="progress" :online="online"
        :locked="!connected || draft.busy || !!draft.sending || !!draft.held || stopping" @refresh="refresh" @generate="generate" @discard="stop"/>
      <div class="compose">
        <button v-if="progress?.state==='candidate'" class="compare" data-compare @click="revisions?.open()">对比候选</button>
        <button v-if="!pinned || newer" class="jump" @click="newer?choose(room.id,true):bottom()"><ArrowDown/>回到最新消息</button>
        <div v-if="!connected" class="row warn" role="alert">
          <template v-if="connection==='disconnected'">连接已断开，重新连接后再发送。<button data-reconnect @click="connect">重新连接</button></template>
          <template v-else>正在重新连接，恢复后会自动同步消息。</template>
        </div>
        <div v-else-if="issue" class="row warn" role="alert">{{issue}}<button @click="refresh">重试</button></div>
        <div v-if="notice || draft.error" class="row warn" role="alert">{{notice || draft.error}}
          <button v-if="draft.error" @click="save(draft)">重试保存</button><button v-else aria-label="关闭提示" @click="notice=''"><X/></button></div>
        <div class="row warn" v-if="draft.cost">超过{{online?'在线':'模拟'}}单次提醒，预计 {{draft.cost}}
          <button data-confirm-cost :disabled="!connected || room.archived" @click="send('confirm')">{{online?'批准本次费用':'确认本次'}}</button><button data-cancel-cost @click="cancelCost(draft,storage)">取消</button></div>
        <div v-if="draft.notice" class="row warn" role="status" data-send-result>{{draft.notice}}
          <button v-if="draft.checked && online" :disabled="!connected || draft.busy" @click="send('withdraw')">作废未提交的请求</button>
          <button v-if="draft.checked && !online" data-resend-chat :disabled="!connected || room.archived" @click="send('resend')">按原操作重发</button>
          <button v-if="!draft.sending" aria-label="关闭提示" @click="draft.notice=''"><X/></button>
        </div>
        <div class="copies" v-if="draft.held || draft.sending && !draft.busy || copies.length">
          <details v-if="draft.held || draft.sending && !draft.busy" class="copy">
            <summary>{{draft.held?'未发送的原文，请核对后移除':draft.sending?.rewrite?'待核对的重生成':draft.sending?.retry?'待核对的回复重试':'查看本次发送原文'}}</summary>
            <textarea v-if="draft.held || draft.sending?.text" aria-label="本次发送原文" readonly :value="draft.held || draft.sending?.text"></textarea>
            <button v-if="draft.held" @click="draft.held=undefined;journal(draft)">已核对，移除原文</button>
          </details>
          <details class="copy" v-for="copy in copies" :key="copy.id" data-chat-copy>
            <summary>本会话有未确认的{{copy.texts.pending?'发送记录':'草稿'}} · {{new Date(copy.time).toLocaleString()}}</summary>
            <textarea aria-label="核对未确认的草稿" readonly :value="copy.texts.text"></textarea>
            <textarea v-if="copy.texts.held || copy.texts.pending" aria-label="核对原文" readonly
              :value="copy.texts.held || pendingCopy(room.id,copy.texts.pending)?.text || '回复重试或无法识别的记录'"></textarea>
            <button v-if="pendingCopy(room.id,copy.texts.pending)" data-check-copy :disabled="!connected || copy.checking" @click="checkCopy(copy)">核对发送</button>
            <span role="status" data-copy-result>{{copy.result}}</span>
            <button @click="discardCopy(copy.id)">已核对，移除副本</button>
          </details>
        </div>
        <div v-if="room.archived" class="warn">世界已归档，恢复后可继续私聊。</div>
        <ChatRequest v-else-if="online" ref="request" :room="room" :text="draft.text" :revision="draft.revision"
          :retry="retry" :locked="draft.busy || !!draft.sending || draft.dirty" @cancel-retry="retry=undefined" @settings="$emit('settings')" @ready="previewId=$event"/>
        <div v-if="!room.archived" class="input-wrap">
          <textarea data-chat-input ref="editor" :value="draft.text" aria-label="私聊输入" maxlength="8000"
            :placeholder="online?'在线私聊 · 模拟历史不会发送':'写下消息…'" @input="input" @click="caret" @keyup="caret" @keydown="key" @compositionstart="composing=true" @compositionend="composing=false"></textarea>
          <div class="row send-bar">
            <button data-shortcut title="切换发送快捷键" @click="shortcut">{{enter?'Enter':'Ctrl+Enter'}} 发送<span> · {{enter?'Shift+Enter':'Enter'}} 换行</span></button>
            <small>{{draft.sending?'下一条暂存本机':draft.dirty?'保存中':draft.text?'草稿已保存':'仅本机'}}{{draft.text.length>6000?' · '+draft.text.length+'/8000':''}}</small>
            <button v-if="waiting" class="halt" :disabled="stopping" data-chat-stop @click="stop"><Square/>停止</button>
            <button class="send" data-send-chat :disabled="!connected || draft.busy || !!draft.cost || !!draft.held || !draft.sending && (online?!previewId || draft.dirty:!draft.text.trim())" @click="send()">
              <SendHorizontal/>{{draft.busy?'确认中…':draft.sending && !draft.cost?'核对发送':retry?.rewrite?'发送重生成':retry?'确认重试':waiting?'插话':'发送'}}</button>
          </div>
        </div>
      </div>
    </div>
    <div class="intro landing" v-else>
      <Feather/><h2>{{issue || (working || !ready?'正在加载会话…':'选择一位角色，开始私聊')}}</h2>
      <button v-if="connection==='disconnected'" data-reconnect @click="connect">重新连接</button>
      <button v-else-if="issue" @click="ready=false;refresh()">重新加载</button>
      <p v-else>默认使用本地模拟。进入会话后可另选在线模型。</p>
    </div>
    <div v-if="room" class="chat-art" :class="{opened:portrait,hidden:hide}">
      <div class="row"><span>人物</span><button aria-label="收起人物" @click="hide=true;portrait=false"><X/></button></div>
      <ZoomImage v-if="room.portrait" data-portrait :id="room.portrait" :title="room.label+'的立绘'" full/>
      <div class="no-look" v-else><UserRound/><span>暂无可展示的立绘</span></div>
      <div class="identity"><h2>{{room.label}}</h2><p>{{room.world}} · {{room.branch}}</p>
        <small>人物档案第 {{room.edition}} 版 · {{short(room.id)}}</small><p>我的身份 · {{room.me}}</p>
          <small v-if="usage" data-live-usage>最近在线 · {{usage.service}} {{usage.model}}<br>
            {{usage.state==='pending'?'待核对':usage.state==='settled'?'已结算':usage.state==='released'?'已释放':'预留中'}} · {{usage.amount??usage.estimate}} {{usage.currency}}
            <template v-if="usage.tokens"> · {{usage.tokens.input}} 入 / {{usage.tokens.output}} 出</template></small></div>
    </div>
  </div>
</template>

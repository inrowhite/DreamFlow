<script setup lang="ts">
import {computed,nextTick,onBeforeUnmount,ref,shallowRef,watch} from 'vue'
import {Clock3,Pause,Play,X} from '@lucide/vue'
import {api,changes,connected,connect} from './service'
import type {World} from './context'
import ClockSummary from './ClockSummary.vue'
import EditCopies from './EditCopies.vue'

type Choice={
  id:string;worldId:string;world:string;name:string;worldRevision:string;branchRevision:string
  label:string;mode:'real'|'frozen';offline:'advance'|'freeze';paused:boolean;story:string|null;notice:string
}
type State={revision:string;activeId:string|null;sleeping:boolean;choices:Choice[]}
type Action='select'|'clear'|'save'|'pause'|'resume'
const props=defineProps<{catalog:World[]}>()
const emit=defineEmits<{worlds:[];life:[branch:string]}>()
const dialog=ref<HTMLDialogElement>(),panel=ref<HTMLElement>(),storyInput=ref<HTMLInputElement>()
const opened=ref(false),busy=ref(false),checking=ref(false),composing=ref(false)
const state=shallowRef<State>(),error=ref(''),notice=ref(''),stale=ref(false)
const current=computed(()=>connected.value && !error.value ? active.value : undefined)
const active=computed(()=>state.value?.choices.find(b=>b.id===state.value?.activeId))
const status=computed(()=>!connected.value || error.value ? '后台待核对' : !state.value ? '后台读取中' :
  !active.value ? '后台未运行' : state.value.sleeping ? '后台休眠中' : active.value.paused ? '后台已暂停' :
  active.value.mode==='frozen' ? '后台已冻结' : '后台运行中')
const running=computed(()=>current.value?.mode==='real' && !current.value.paused && !state.value?.sleeping)
const chosen=ref(''),confirmation=ref<'select'|'clear'>()
const target=computed(()=>state.value?.choices.find(b=>b.id===chosen.value))
const label=ref(''),story=ref(''),reset=ref(false)
const mode=ref<Choice['mode']>('real'),offline=ref<Choice['offline']>('advance')
const editOwner={},baseline=ref(''),abandon=shallowRef<()=>void>()
const input=computed(()=>JSON.stringify([label.value,story.value,reset.value,mode.value,offline.value]))
const dirty=computed(()=>!!chosen.value && input.value!==baseline.value)
let choosing=false
watch(input,()=>{
  if(choosing || !opened.value)return
  window.noteEdit?.(editOwner,dirty.value?{branch:chosen.value,actor:null,viewer:'clock',kind:'clock',
    fields:{显示名:label.value,故事时间:story.value,时间模式:mode.value==='real'?'现实时间':'冻结',
      离线策略:offline.value==='advance'?'随现实推进':'冻结',重设时间:reset.value?'已选择':'未选择'}}:null)
},{flush:'sync'})
function leaving(next:()=>void){
  if(busy.value)return
  if(!dirty.value){next();return}
  abandon.value=next
  void nextTick(()=>dialog.value?.querySelector<HTMLButtonElement>('[data-clock=keep]')?.focus())
}
function discard(){
  const next=abandon.value
  abandon.value=undefined
  if(next){window.noteEdit?.(editOwner,null);next()}
}
function changeChoice(e:Event){
  const field=e.target as HTMLSelectElement,id=field.value
  field.value=chosen.value
  if(id!==chosen.value)leaving(()=>choose(id))
}
const retime=computed(()=>!target.value?.story || reset.value)
const invalid=computed(()=>label.value.length>40 ? '显示名最多 40 个字符。' :
  retime.value && (!story.value || !/^\d{4}-/.test(story.value) || storyInput.value?.validity.valid===false)
    ? '请填入完整的故事日期和时间。' : '')
const locked=computed(()=>busy.value || checking.value || !connected.value || !!error.value ||
  !state.value || state.value.sleeping || stale.value)

function name(b:Choice){
  const text=b.world+' / '+b.name
  return state.value?.choices.some(other=>other.id!==b.id && other.world===b.world && other.name===b.name)
    ? text+' · '+b.id.slice(0,8) : text
}
function time(value:string|null){return value?.replace('T',' ') ?? '未设置'}
function choose(id:string){
  choosing=true
  chosen.value=id
  const b=target.value
  label.value=b?.label ?? ''
  story.value=b?.story ?? ''
  reset.value=false
  mode.value=b?.mode ?? 'real'
  offline.value=b?.offline ?? 'advance'
  baseline.value=input.value
  choosing=false
  notice.value=''
  confirmation.value=undefined
}
function clearConfirmation(){
  if(!confirmation.value)return
  const prior=confirmation.value
  confirmation.value=undefined
  void nextTick(()=>dialog.value?.querySelector<HTMLButtonElement>('[data-clock='+prior+']')?.focus())
}
function review(action:'select'|'clear'){
  if(locked.value || !opened.value || confirmation.value)return
  if(action==='select' ? !target.value || target.value===active.value || invalid.value : !active.value)return
  confirmation.value=action
  notice.value=''
  void nextTick(()=>{
    if(panel.value)panel.value.scrollTop=0
    dialog.value?.querySelector<HTMLButtonElement>('[data-clock=cancel]')?.focus()
  })
}
let trigger:HTMLElement|null,sequence=0,timer=0
let requested:string|undefined
function close(){
  if(busy.value)return
  ++sequence
  queued=reading=checking.value=false
  opened.value=composing.value=false
  window.clearInterval(timer)
  dialog.value?.close()
  if(trigger?.isConnected)trigger.focus()
  else document.querySelector<HTMLElement>('[data-background]')?.focus()
}
function cancel(){
  if(composing.value || busy.value)return
  if(abandon.value)abandon.value=undefined
  else if(confirmation.value)clearConfirmation()
  else leaving(close)
}
function open(id?:string){
  if(opened.value)return
  trigger=document.activeElement as HTMLElement
  requested=id
  choose('')
  opened.value=true
  dialog.value?.showModal()
  if(panel.value)panel.value.scrollTop=0
  dialog.value?.querySelector<HTMLButtonElement>('[data-clock=close]')?.focus()
  void read(true)
  timer=window.setInterval(()=>{
    if(running.value && !document.hidden && !checking.value && !reading && !stale.value)void read()
  },1000)
}

// 同一快照内使用后端提供的真实生活分支。浏览页和演示标签不参与构造命令。
function scope(){
  return [state.value?.revision,state.value?.activeId,active.value?.worldRevision,
    target.value?.worldRevision,target.value?.branchRevision,state.value?.sleeping].join('/')
}
function receive(view:State){
  if(!view?.revision || !Array.isArray(view.choices) ||
    (view.activeId!==null && !view.choices.some(b=>b.id===view.activeId && b.story)))throw new Error()
  state.value=view
  error.value=''
}
function invalidate(){
  stale.value=true
  notice.value=''
  clearConfirmation()
}
let reading=false,queued=false
async function read(initial=false,retry=false){
  if(!connected.value)return
  if(busy.value || checking.value){queued=true;return}
  const ticket=++sequence
  checking.value=initial || retry
  reading=true
  try{
    const view:State=await api('clock',undefined,AbortSignal.timeout(10000))
    if(ticket!==sequence)return
    const old=scope()
    receive(view)
    if(!opened.value)return
    if(initial || retry){
      stale.value=false
      const id=requested ?? view.activeId ?? ''
      if(initial || !chosen.value || !target.value)choose(id)
      requested=undefined
      if(chosen.value && !target.value){
        choose('')
        notice.value='原分支已不可用，请重新选择。'
      }else if(retry)notice.value='已重新读取后台状态。请核对设置后再操作。'
    }else if(scope()!==old)invalidate()
  }catch{
    if(ticket!==sequence)return
    invalidate()
    error.value='未能读取分支时钟，请重新核对。'
  }finally{
    if(ticket===sequence){
      checking.value=reading=false
      if(queued){queued=false;refresh()}
    }
  }
}
async function submit(action:Action){
  if(!opened.value || locked.value || !state.value)return
  const edit=action==='save' || action==='select'
  const b=edit?target.value:active.value
  if(!b || (edit && invalid.value) || (action==='select' || action==='clear'
    ? confirmation.value!==action : confirmation.value!==undefined))return
  const command={
    revision:state.value.revision,activeId:state.value.activeId,activeWorldRevision:active.value?.worldRevision ?? null,
    branchId:b.id,worldId:b.worldId,worldRevision:b.worldRevision,branchRevision:b.branchRevision,action,
    settings:edit?{label:label.value,mode:mode.value,offline:offline.value,
      story:retime.value?(story.value.length===16?story.value+':00':story.value):null}:undefined
  }
  ++sequence
  reading=false
  busy.value=true
  notice.value=''
  try{
    const view:State=await api('clock',command,AbortSignal.timeout(15000))
    if(!connected.value)throw new Error()
    receive(view)
    confirmation.value=undefined
    if(edit){window.noteEdit?.(editOwner,null);choose(b.id)}
    notice.value=({select:'已设置后台分支。',save:'时钟设置已保存。',clear:'已停止后台时钟。',
      pause:'已暂停时钟。主动聊天仍可使用。',resume:'已解除暂停。不会补发消息。'})[action]
    if(panel.value)panel.value.scrollTop=0
  }catch(e){
    invalidate()
    error.value=e instanceof Error && 'status' in e && [400,403,404,409].includes(Number(e.status))
      ? e.message : '提交结果尚未确认。请重新读取当前状态，不会自动重发。'
  }finally{
    busy.value=false
    if(queued){queued=false;refresh()}
  }
}
function refresh(){if(!error.value)void read()}
watch(()=>props.catalog,refresh)
watch(connected,ok=>{
  if(ok)void read()
  else{
    ++sequence
    reading=checking.value=false
    invalidate()
  }
},{immediate:true})
changes.on('clock',refresh)
changes.on('archive',refresh)
onBeforeUnmount(()=>{
  ++sequence
  window.clearInterval(timer)
  changes.off('clock',refresh)
  changes.off('archive',refresh)
})
defineExpose({open,cancel,opened,current,status,running})
</script>

<template>
  <dialog ref="dialog" class="clock-panel" aria-labelledby="clock-heading" @cancel.prevent="cancel"
    @compositionstart="composing=true" @compositionend="composing=false">
    <div class="clock-title">
      <h2 id="clock-heading"><Clock3/>后台时钟</h2>
      <button data-clock="close" aria-label="关闭后台时钟" :disabled="busy || !!abandon" @click="leaving(close)"><X/></button>
    </div>
    <section v-if="opened" ref="panel" class="clock-body" :inert="!!abandon">
      <template v-if="confirmation && !stale">
        <h3>{{confirmation==='clear'?'停止后台时钟？':'确认后台分支'}}</h3>
        <p v-if="active" class="previous">将停止推进　<strong>{{name(active)}}</strong><br>
          {{time(active.story)}} · 保留当前进度</p>
        <p v-if="confirmation==='select' && target" class="next">将启用　<strong>{{name(target)}}</strong><br>
          {{label}} {{time(retime ? story : target.story)}} · {{mode==='real'?'现实时间':'冻结模式'}} ·
          {{offline==='advance'?'离线推进':'离线冻结'}}{{target.paused?' · 保持暂停':''}}</p>
        <p>切换或停止后台时钟将撤销原分支的自动互动授权。当前浏览位置、已发送的消息和费用记录都会保留。</p>
      </template>
      <template v-else-if="!error && connected && state">
        <div v-if="active" class="clock-now">
          <div class="clock-row">
            <strong :class="{running}">{{status}}</strong>
            <button v-if="active.paused" data-clock="resume" :disabled="locked" @click="submit('resume')"><Play/>解除暂停</button>
            <button v-else data-clock="pause" :disabled="locked" @click="submit('pause')"><Pause/>暂停时钟</button>
            <button data-clock="clear" :disabled="locked" @click="review('clear')">停止后台</button>
          </div>
          <strong>{{name(active)}}</strong>
          <div class="story">{{active.label || '故事时间'}} <time data-clock="now">{{time(active.story)}}</time></div>
          <span>{{active.mode==='real'?'现实时间':'冻结模式'}} · {{active.offline==='advance'?'离线随现实推进':'离线冻结'}}</span>
          <button data-clock="life" class="life" :disabled="locked" @click="leaving(()=>{if(active){close();emit('life',active.id)}})">查看作息、事件与活动</button>
          <p v-if="active.notice" role="alert">{{active.notice}}</p>
        </div>
        <p v-else>未选择后台生活分支。浏览其他世界或设置默认分支，都不会启动时钟。</p>
        <p v-if="active && (state.sleeping || active.paused || active.mode==='frozen')" class="hint">
          {{state.sleeping?'宿主休眠，唤醒后按离线策略接续。':active.paused?'已手动暂停，恢复时不追赶暂停时长。':'冻结模式保持故事时间，仍可手动触发生活互动。'}}
        </p>
        <ClockSummary v-if="active && !stale && !checking" :branch="active.id" :revision="state.revision"/>
        <p class="hint">运行时钟不会开启自动互动。请在「查看作息、事件与活动」中切到「作者管理」再选择「自动互动」。恢复后不补发，计费日期按现实时间。</p>
        <p v-if="!state.choices.length">请到「世界」添加生活分支，或体验「九州仙途」。创作分支保持冻结。</p>
        <fieldset v-else :disabled="locked">
          <label>生活分支
            <select data-clock="target" :value="chosen" @change="changeChoice">
              <option value="" disabled>请选择世界与生活分支</option>
              <option v-for="b in state.choices" :key="b.id" :value="b.id">{{name(b)}}</option>
            </select>
          </label>
          <template v-if="target">
            <EditCopies v-if="!stale" :branch="target.id" :actor="null" viewer="clock" kind="clock"/>
            <div class="pair">
              <label>{{retime?'故事起点':'选中时的故事时间'}}
                <input ref="storyInput" data-clock="story" type="datetime-local" required step="1"
                  min="0001-01-01T00:00" max="9999-12-31T23:59:59" v-model="story" :disabled="!retime">
              </label>
              <label>显示名（可选）<input data-clock="label" type="text" v-model="label" placeholder="例如 景明元年"></label>
            </div>
            <label v-if="target.story" class="reset"><input type="checkbox" data-clock="reset" v-model="reset">
              重新指定故事时间，不勾选则保留时钟进度</label>
            <div class="pair">
              <label>时间模式
                <select data-clock="mode" v-model="mode"><option value="real">现实时间</option><option value="frozen">冻结</option></select>
              </label>
              <label>完全退出或休眠时
                <select data-clock="offline" v-model="offline"><option value="advance">随现实推进</option><option value="freeze">冻结</option></select>
              </label>
            </div>
            <p class="hint">只有正在运行的现实时间分支会推进。暂停、冻结、切换到其他分支或归档后，时钟都将停留在原时点。</p>
            <p v-if="invalid" class="hint">{{invalid}}</p>
          </template>
        </fieldset>
      </template>
      <p v-else-if="!error && connected">正在读取后台状态…</p>
    </section>
    <div v-if="opened" class="clock-actions">
      <template v-if="abandon">
        <p role="alert">时钟设置尚未保存。</p>
        <button data-clock="keep" @click="abandon=undefined">继续编辑</button>
        <button data-clock="discard" @click="discard">放弃输入并继续</button>
      </template>
      <template v-else>
      <p v-if="!connected" role="alert">已断开连接。请重新连接后核对后台状态。</p>
      <p v-else-if="error || stale" role="alert">{{error || '后台或分支信息已变更，请重新核对。'}}</p>
      <p v-else-if="busy || notice" role="status">{{busy?'正在提交…':notice}}</p>
      <button v-if="!connected" @click="connect">重新连接</button>
      <button v-else-if="error || stale" data-clock="retry" :disabled="busy || checking" @click="read(false,true)">重新核对</button>
      <template v-else-if="confirmation">
        <button data-clock="cancel" :disabled="busy" @click="cancel">取消</button>
        <button data-clock="confirm" class="primary" :disabled="locked" @click="submit(confirmation)">
          {{confirmation==='clear'?'确认停止':active?'确认切换':'确认启用'}}
        </button>
      </template>
      <template v-else-if="target">
        <button data-clock="save" :class="{primary:target===active}" :disabled="locked || !!invalid" @click="submit('save')">
          {{target===active?'保存设置':'只保存设置'}}
        </button>
        <button v-if="target!==active" data-clock="select" class="primary" :disabled="locked || !!invalid" @click="review('select')">
          {{active?'切换到此分支':'设为后台'}}
        </button>
      </template>
      <button v-else-if="!state?.choices.length" :disabled="locked" @click="close();emit('worlds')">前往世界</button>
      <button v-else @click="leaving(close)">关闭</button>
      </template>
    </div>
  </dialog>
</template>

<style scoped>
.clock-panel {width:min(564px,94vw);max-height:92dvh;overflow:hidden;background:var(--base);color:var(--ink);
  border:1px solid var(--edge);border-radius:var(--card-radius);padding:0;box-shadow:0 20px 65px #0008}
.clock-panel[open] {display:flex;flex-direction:column}
.clock-title,.clock-actions,.clock-row {display:flex;align-items:center;gap:8px;flex-wrap:wrap}
.clock-title,.clock-actions {padding:12px 20px;flex:none}
.clock-title {justify-content:space-between;border-bottom:1px solid var(--line)}
.clock-title svg {color:var(--accent)}
.clock-actions {justify-content:flex-end;border-top:1px solid var(--line)}
.clock-actions p {flex:1;min-width:160px;margin:0;line-height:1.6;overflow-wrap:anywhere}
.clock-body {padding:16px 22px;overflow:auto;overflow-wrap:anywhere;user-select:text}
.clock-row {margin-bottom:6px}
.clock-row strong {margin-right:auto;color:var(--warn)}
.clock-row .running,.next {color:var(--good)}
.previous {color:var(--warn)}
h2,h3,p {margin:0}
h2 {font-size:18px}
h3 {font-size:17px}
p {line-height:1.65}
p+p,h3+p,fieldset {margin-top:12px}
.clock-now {padding:12px 16px;border-radius:var(--radius);background:var(--raised);margin-bottom:12px}
.clock-now span,.hint,.reset {font-size:13px;color:var(--secondary)}
.clock-now .life {color:var(--accent);padding-inline:0;margin-top:5px}
.story {display:flex;align-items:baseline;gap:8px;flex-wrap:wrap;color:var(--accent);margin:4px 0}
time {font-variant-numeric:tabular-nums;font-size:21px;color:var(--ink)}
fieldset,.pair,label {display:grid;min-width:0;gap:6px;padding:0;border:0}
fieldset {gap:14px;margin-inline:0}
label {color:var(--body)}
.reset {display:flex;align-items:center}
.pair {grid-template-columns:minmax(0,1.15fr) minmax(0,1fr);gap:12px}
select,input {min-width:0;width:100%;background:var(--input);border:1px solid var(--control);border-radius:var(--radius);padding:8px;min-height:40px}
input[type=checkbox] {width:16px;height:16px;min-height:0}
button {min-height:36px}
.clock-row button {font-size:13px;gap:6px;padding:6px 8px}
.clock-row button svg {width:15px}
.primary {color:var(--on-action);background:var(--action);font-weight:600}
.primary:hover:enabled {background:var(--action-hover)}
button:disabled,select:disabled,input:disabled {cursor:default;opacity:.65}
@media(max-height:620px){
  .clock-actions,.clock-title {padding:7px 14px}
  .clock-body {padding:12px 16px}
}
@media(max-width:560px){.pair {grid-template-columns:1fr}}
</style>

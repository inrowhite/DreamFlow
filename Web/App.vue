<script setup lang="ts">
import ResourceReview from './ResourceReview.vue'
import WorldPage from './WorldPage.vue'
import ClockPanel from './ClockPanel.vue'
import {defineAsyncComponent} from 'vue'
import PeoplePage from './PeoplePage.vue'
import { computed, nextTick, ref, watch } from 'vue'
import { workspace } from './workspace'
import { NConfigProvider, darkTheme, NButton } from 'naive-ui'
import { Globe, UserRound, BookOpen, MessageSquareMore, Layers, Settings, Feather, Archive, PanelRight, X, Coins, CircleCheck, Activity } from '@lucide/vue'
import { api, directory, connect, connected, connection, problem } from './service'
import './style.css'
import Providers from './Providers.vue'
import Billing from './Billing.vue'
import Agents from './Agents.vue'
const Online=defineAsyncComponent(()=>import('./Online.vue'))
const LifePanel=defineAsyncComponent(()=>import('./LifePanel.vue'))

const tokens=getComputedStyle(document.documentElement)
const color=(name:string)=>tokens.getPropertyValue('--'+name).trim()
const theme={common:{primaryColor:color('action'),primaryColorHover:color('action-hover'),
  primaryColorPressed:color('accent'),bodyColor:color('canvas'),textColorBase:color('ink'),
  successColor:color('good'),warningColor:color('warn'),errorColor:color('error')}}
const pages = [
  ['世界', '我的世界', '还没有世界', '新建世界，或从已有的设定复制。'],
  ['角色', '角色图鉴', '还没有角色', '从一个名字开始，创建角色原型。'],
  ['小说', '我的书架', '还没有作品', '章节编辑与定稿将在写作模块开放。'],
  ['聊天', '会话', '还没有会话', '新建群聊或从角色图鉴开始私聊。'],
  ['记忆', '记忆管理', '还没有记忆', '记录与来源审核暂未开放。'],
  ['设置', '设置', '本地数据', '备份将数据库和资源原图保存在数据目录的 Backups 文件夹。包含已保存的草稿、外观历史、示例归属和两本账。']
]
const icons = [Globe, UserRound, BookOpen, MessageSquareMore, Layers, Settings]
const { copies, discard, recordInput, ui, module, view, current, worlds, catalog, refresh, listing, catalogError,
  browse, draft, open, close, saveState, flush, loaded, resize, main, editor, start } = workspace()
const worldPage = ref<InstanceType<typeof WorldPage>>()
const peoplePage = ref<InstanceType<typeof PeoplePage>>()
const ChatPage=defineAsyncComponent(()=>import('./ChatPage.vue'))
const chatTarget=ref(''),chatOnline=ref(false),chatRequest=ref(0)
function enterChat(id:string){
  chatTarget.value=id
  chatRequest.value++
  open(3)
  void refresh()
}
watch(module,value=>{if(value!==3){chatTarget.value='';chatOnline.value=false}})
async function resumeRecord(link:import('./creation').DraftLink){
  open(link.kind==='world'?0:1)
  await nextTick()
  if(link.kind==='world')worldPage.value?.resume(link)
  else peoplePage.value?.resume(link)
}
async function beginPerson(){
  ui.panel=false
  open(1)
  await nextTick()
  peoplePage.value?.createFromIdea()
}
const selectedWorld = computed(()=>catalog.value.find(w=>w.id===ui.active))
const clock=ref<InstanceType<typeof ClockPanel>>()
const life=ref<InstanceType<typeof LifePanel>>(),lifeBranch=ref('')
const background=computed(()=>clock.value?.current)
const clockStatus=computed(()=>clock.value?.status ?? '后台读取中')
const clockTitle=computed(()=>background.value
  ? clockStatus.value+' · '+background.value.world+' / '+background.value.name : clockStatus.value)
async function prepareArchive(){
  return await flush() && await (window.flushChat?.()??true)
}
function title(id:number|string) {
  return typeof id==='number' ? pages[id][1] : catalog.value.find(w=>w.id===id)?.settings.name ?? '世界暂不可用'
}
const focus = ref(false)
const tabbing = ref(false)
window.addEventListener('pointerdown',()=>{tabbing.value=false},true)
const search = ref('')
function launch(i:number) {
  ui.welcome = false
  open(i)
  if (i !== 5) ui.panel = true
  else { ui.panel = false; section.value = 'models' }
}
function find() {
  const input = editor.value
  if (!input || !search.value) return
  let start = input.value.indexOf(search.value,input.selectionEnd)
  if (start<0) start = input.value.indexOf(search.value)
  if (start>=0) { input.focus(); input.setSelectionRange(start,start+search.value.length) }
}
window.addEventListener('keydown', e => {
  if (e.isComposing || !loaded.value) return
  const k = e.key.toLowerCase()
  tabbing.value=k==='tab'
  if(lifeBranch.value || clock.value?.opened){
    if(k==='escape'){
      if(lifeBranch.value)life.value?.cancel()
      else clock.value?.cancel()
    }
    else if(k!=='f11' && !(e.ctrlKey && ['s','w','f','n'].includes(k)))return
    e.preventDefault()
    return
  }
  if (document.querySelector('main dialog[open],dialog.character-trial[open]')) return
  if (popup.value) {
    if (k==='escape') popup.value=''
    else if (k==='tab') dialog.value?.querySelector('button')?.focus()
    else if (!(e.ctrlKey && ['s','w','f','n'].includes(k)) && k!=='f11') return
    e.preventDefault()
    return
  }
  if (k==='escape') {
    if (focus.value) focus.value=false
    else ui.panel=false
  } else if (k==='f11') focus.value=!focus.value
  else if (e.ctrlKey && k==='s') void flush()
  else if (e.ctrlKey && k==='w') close(ui.active)
  else if (e.ctrlKey && (k==='f' || k==='n')) {
    ui.panel=true
    requestAnimationFrame(() => (k==='f' ? document.querySelector<HTMLInputElement>('aside [type=search]') : editor.value)?.focus())
  } else return
  e.preventDefault()
})
const page = computed(() => pages[module.value])

const popup = ref('')
const dialog = ref<HTMLDialogElement>()
let trigger: HTMLElement | null = null
watch(popup, value => {
  if (value) {
    trigger = document.activeElement as HTMLElement
    dialog.value?.showModal()
    dialog.value?.querySelector('button')?.focus()
  } else {
    dialog.value?.close()
    const target = trigger?.isConnected && trigger!==document.body
      ? trigger : document.querySelector<HTMLElement>('nav [aria-current=true]')
    target?.focus()
  }
}, {flush:'post'})

const feedback = ref('')
const section = ref('models')
const busy = ref(false)
async function backup() {
  if (busy.value || !connected.value) return
  busy.value = true
  feedback.value = '正在保存并校验备份…'
  try {
    if (!await flush()) { feedback.value='请先重试保存草稿'; return }
    feedback.value = '已校验备份 ' + (await api('backup', {})).name
  }
  catch (error) {
    feedback.value = error instanceof Error && (error.message.includes('空间不足') || error.message.includes('校验失败'))
      ? error.message : '备份失败，请检查目录权限和剩余空间。'
  }
  finally { busy.value = false }
}


</script>

<template>
  <n-config-provider :theme="darkTheme" :theme-overrides="theme">
    <div v-if="!loaded" class="loading">{{ problem || '正在恢复工作区…' }}
      <button v-if="connection==='disconnected'" data-reconnect @click="start">重新连接</button>
    </div>
    <div v-else class="shell" :class="{focus}" :data-ready="connected || undefined" :data-connection="connection">
      <button class="skip-main" :class="{tabbing}" @click="main?.focus()">跳到正文</button>
      <header>
        <strong><img src="../design/logo/DreamFlow.svg" width="28" height="28" alt="">DreamFlow</strong>
        <div class="tabs" :class="{chatTabs:module===3}">
          <div v-for="id in ui.tabs" :key="id" :class="{selected:id===ui.active}">
            <button @click="open(id)" :title="title(id)"><component :is="icons[typeof id==='number'?id:0]"/><span>{{ title(id) }}</span></button>
            <button v-if="ui.tabs.length>1 || id!==0" :aria-label="'关闭'+title(id)" @click="close(id)"><X/></button>
          </div>
        </div>
        <div v-if="module!==3" class="browse" title="仅切换浏览位置，不会更改手稿目标或后台分支">
          <span>浏览范围</span>
        <select aria-label="浏览世界" :value="view.world" @change="browse(($event.target as HTMLSelectElement).value)">
          <option v-for="world in worlds" :value="world.id" :key="world.id" :disabled="catalog.some(w=>w.id===world.id && w.archived)">{{ world.name }}</option>
        </select>
        <select aria-label="浏览分支" v-model="view.branch" :disabled="current.branches.length<2">
          <option v-for="b in current.branches" :value="b.id" :key="b.id">{{ b.name }}</option>
        </select>
        </div>
        <button data-background :aria-label="clockTitle+'，查看状态'" :title="clockTitle" :class="{running:clock?.running}"
          aria-haspopup="dialog" @click="clock?.open()">
          <Activity/><span>{{clockStatus}}</span>
          <span v-if="background" class="background-name"><span>{{background.world}}</span> / <span>{{background.name}}</span></span>
        </button>
      </header>
      <nav>
        <button v-for="(item,i) in pages" :key="i" :aria-current="module===i" @click="open(i)">
          <component :is="icons[i]"/>{{ item[0] }}<small v-if="i===2 || i===4">预告</small>
        </button>
      </nav>
      <div class="body">
      <main ref="main" :class="{chatMain:module===3}" tabindex="-1" @scroll="view.scroll=main!.scrollTop">
        <div v-if="module!==3" class="heading"><h1>{{ selectedWorld ? '世界详情' : page[1] }}</h1>
          <div class="page-actions">
          <button :aria-expanded="ui.panel" @click="ui.panel=!ui.panel"><PanelRight/>{{ ui.panel?'收起随手记':'随手记' }}</button>
          <button v-if="ui.active===0 && catalog.length" class="new-world" data-new-world :disabled="!!catalogError || listing" @click="worldPage?.create()">＋ 创建世界</button>
          </div>
        </div>
        <p v-if="problem" role="alert">{{ problem }}</p>
        <details v-for="copy in module===3?[]:copies" :key="copy.id" data-recovery :data-creation-copy="copy.kind??undefined">
          <summary>发现未确认的{{copy.kind==='person'?'角色':copy.kind==='world'?'世界':'本机'}}草稿
            {{copy.draftId?.slice(0,5)}} · {{ new Date(copy.time).toLocaleString() }} · 展开核对</summary>
          <p v-if="copy.kind">{{copy.newer?'本机已有其他修订，请先对照最新手稿。':''}}副本只供核对。请复制需要的文字到{{copy.kind==='person'?'角色':'世界'}}草稿，保存后再移除副本。</p>
          <p v-else>已保存内容未被覆盖。请复制需要的文字到随手记，确认保存后再移除副本。</p>
          <label v-for="(text,id) in copy.texts" :key="id">{{copy.kind?'':pages[Number(String(id).split('/')[0])]?.[0]+' · '}}{{id}}
            <textarea readonly :value="text" @focus="($event.target as HTMLTextAreaElement).select()"></textarea>
          </label>
          <button @click="discard(copy.id,!!copy.kind)">已核对，移除此副本</button>
        </details>
        <div v-if="ui.active===5" class="preferences">
          <div class="sections">
            <button data-models :aria-pressed="section==='models'" @click="section='models'"><Settings/>模型供应商</button>
            <button data-agents :aria-pressed="section==='agents'" @click="section='agents'"><Feather/>Agent 与试聊</button>
            <button data-billing :aria-pressed="section==='billing'" @click="section='billing'"><Coins/>模拟用量与预算</button>
            <button data-online :aria-pressed="section==='online'" @click="section='online'"><Globe/>在线调用</button>
            <button data-storage :aria-pressed="section==='storage'" @click="section='storage'"><Archive/>数据与备份</button>
            <button data-personal :aria-pressed="section==='personal'" @click="section='personal'"><UserRound/>个人资料</button>
          </div>
          <Providers @navigate="section=$event" :visible="section==='models'" v-show="section==='models'"/>
          <Agents @navigate="section=$event" v-if="section==='agents'"/>
          <Billing @resume="resumeRecord" @navigate="section=$event" v-if="section==='billing'"/>
          <Online @resume="resumeRecord" @navigate="section=$event" v-if="section==='online'"/>
          <PeoplePage v-if="section==='personal'" identity :worlds="catalog" :error="catalogError" :refresh="refresh"/>
          <section v-show="section==='storage'" class="settings">
          <h2><Archive/>{{ page[2] }}</h2>
          <p>{{ page[3] }}</p>
          <p>临时试聊和候选正文、尚未入库的收件文件、凭据、缩略图及日志不随备份迁移。请先核对未结算用量，换机需重新配置密钥。</p>
          <p>数据目录</p><code>{{ directory }}</code>
          <ResourceReview v-if="section==='storage'"/>
          <n-button data-backup type="primary" :loading="busy" :disabled="busy || !connected" @click="backup">立即备份</n-button>
          <p role="status">{{ feedback }}</p>
          </section>
        </div>
        <WorldPage v-else-if="module===0" ref="worldPage" :worlds="catalog" :current="selectedWorld"
          :background="background" :clock-status="clockStatus" @clock="clock?.open($event)" @life="lifeBranch=$event"
          :ui="ui" :error="catalogError" :loading="listing" :refresh="refresh" :prepare-archive="prepareArchive" @open="open" @launch="launch" @begin-person="beginPerson" @chat="enterChat"/>
        <PeoplePage ref="peoplePage" v-else-if="module===1" :worlds="catalog" :error="catalogError" :refresh="refresh" :prepare-archive="prepareArchive" :context="view.world" :context-branch="view.branch" @worlds="open(0)" @chat="enterChat"/>
        <ChatPage @catalog="refresh" @mode="chatOnline=$event" @settings="open(5);section='models'" v-else-if="module===3" :target="chatTarget" :request="chatRequest" @worlds="open(0)" @people="open(1)" @notes="ui.panel=!ui.panel"/>
        <section v-else class="empty">
          <img src="./horizon.svg" alt="">
          <h2>{{ page[2] }}</h2><p>{{ page[3] }}</p>
        </section>
      </main>
      <aside v-if="ui.panel" :style="{width:ui.width+'px'}">
        <div class="grip" role="separator" aria-label="草稿面板宽度" aria-orientation="vertical"
          :aria-valuenow="ui.width" tabindex="0" @pointerdown="resize"
          @keydown.left.prevent="ui.width=Math.min(540,ui.width+20)"
          @keydown.right.prevent="ui.width=Math.max(320,ui.width-20)"></div>
        <div class="heading"><h2>随手记</h2><button aria-label="关闭草稿" @click="ui.panel=false"><X/></button></div>
        <p>{{ page[0] }} · {{ current.name }} · {{ current.branches.find(b=>b.id===view.branch)?.name }}</p>
        <input type="search" v-model="search" placeholder="查找草稿内容，回车定位" @keydown.enter="find">
        <textarea :key="ui.active+view.world+view.branch" v-model="draft.text" maxlength="8000" ref="editor" placeholder="写下灵感…"
          @scroll="draft.scroll=editor!.scrollTop" @select="draft.caret=editor!.selectionStart"
          @keyup="draft.caret=editor!.selectionStart" @click="draft.caret=editor!.selectionStart"
          @input="recordInput(editor!.value);draft.caret=editor!.selectionStart"></textarea>
        <p>仅保存在本机 · {{ draft.text.length }}/8000 · Ctrl+S 保存</p>
      </aside>
      </div>
      <footer>
        <button data-ledger @click="section=chatOnline?'online':'billing';open(5);ui.panel=false"><Coins/>{{chatOnline?'在线账本':'模拟账本'}}</button>
        <button @click="saveState.includes('失败') ? flush() : popup='保存详情'"><CircleCheck/>{{ saveState }}</button>
        <span>{{ connected ? '本机服务已连接' : connection==='disconnected' ? '连接已断开' : '正在重新连接…' }}</span>
        <button v-if="connection==='disconnected' && module!==3" data-reconnect @click="connect">重新连接</button>
      </footer>
      <dialog ref="dialog" role="dialog" aria-labelledby="popup-title" @cancel.prevent="popup=''" @click.self="popup=''">
        <section>
          <button aria-label="关闭" @click="popup=''"><X/></button>
          <h2 id="popup-title">{{ popup }}</h2>
          <p v-if="popup==='保存详情'">{{ saveState }}。这里只记录工作区与随手记。人物与世界的创作草稿须单独正式保存。数据仅保存在本机，可在设置中手动备份。</p>
        </section>
      </dialog>
      <ClockPanel ref="clock" :catalog="catalog" @worlds="open(0);ui.panel=false" @life="lifeBranch=$event"/>
      <LifePanel v-if="lifeBranch" :key="lifeBranch" ref="life" :branch="lifeBranch" @close="lifeBranch=''"
        @clock="clock?.open($event)" @room="enterChat" @budget="section='billing';open(5);ui.panel=false"/>
    </div>
  </n-config-provider>
</template>

<script setup lang="ts">
import { worlds } from './context'
import { computed, ref } from 'vue'
import { defineStore } from 'pinia'
import { NConfigProvider, darkTheme, NButton } from 'naive-ui'
import { Globe, UserRound, BookOpen, MessageSquareMore, Layers, Settings, Feather, Archive, PanelRight, X, ChevronDown, Coins, CircleCheck, Activity } from 'lucide-vue-next'
import { api, directory, connect, connected, problem } from './service'
import './style.css'

const pages = [
  ['世界', '我的世界', '还没有世界', '世界与分支管理将在后续版本开放。'],
  ['角色', '角色图鉴', '还没有角色', '角色档案与换装将在后续版本开放。'],
  ['小说', '我的书架', '还没有作品', '章节编辑与定稿将在写作模块开放。'],
  ['聊天', '会话', '还没有会话', '私聊与群聊暂未开放。'],
  ['记忆', '记忆管理', '还没有记忆', '记录与来源审核暂未开放。'],
  ['设置', '设置', '本地数据', '备份包含数据库和资源文件，保存在数据目录的 Backups 文件夹。']
]
const icons = [Globe, UserRound, BookOpen, MessageSquareMore, Layers, Settings]
const ui = defineStore('workspace', { state: () => ({ active: 0, world: '', branch: '' }) })()
const page = computed(() => pages[ui.active])
const current = computed(() => worlds.find(w => w.id === ui.world)!)
const popup = ref('')
const saveState = ref('暂无更改')
const feedback = ref('')
const busy = ref(false)
async function backup() {
  busy.value = true
  try { feedback.value = '已校验备份 ' + (await api('backup', {})).name }
  catch { feedback.value = '备份失败，请检查目录权限和剩余空间。' }
  finally { busy.value = false }
}
function open(id: number) { ui.active = id }
void connect()
</script>

<template>
  <n-config-provider :theme="darkTheme" :theme-overrides="{ common: {primaryColor:'#b398ff', primaryColorHover:'#ccbaff'} }">
    <div class="shell" :data-ready="connected || undefined">
      <header>
        <strong><Feather/>DreamFlow</strong>
        <select aria-label="浏览世界" v-model="ui.world" @change="ui.branch=current.branches[0].id">
          <option v-for="world in worlds" :value="world.id" :key="world.id">{{ world.name }}</option>
        </select>
        <select aria-label="浏览分支" v-model="ui.branch" :disabled="!ui.world">
          <option v-for="b in current.branches" :value="b.id" :key="b.id">{{ b.name }}</option>
        </select>
        <button data-background @click="popup='后台状态'"><Activity/>后台未运行</button>
      </header>
      <nav>
        <button v-for="(item,i) in pages" :key="i" :aria-current="ui.active===i" @click="open(i)">
          <component :is="icons[i]"/>{{ item[0] }}
        </button>
      </nav>
      <main>
        <div class="heading"><h1>{{ page[1] }}</h1></div>
        <p v-if="problem" role="alert">{{ problem }}</p>
        <section v-if="ui.active===5" class="settings">
          <h2><Archive/>{{ page[2] }}</h2>
          <p>{{ page[3] }}</p>
          <p>数据目录</p><code>{{ directory }}</code>
          <n-button data-backup type="primary" :loading="busy" :disabled="!connected" @click="backup">立即备份</n-button>
          <p role="status">{{ feedback }}</p>
        </section>
        <section v-else class="empty">
          <img src="./horizon.svg" alt="">
          <h2>{{ page[2] }}</h2><p>{{ page[3] }}</p>
        </section>
      </main>
      <footer>
        <button @click="popup='今日费用'"><Coins/>今日无调用</button>
        <button @click="popup='保存详情'"><CircleCheck/>{{ saveState }}</button>
        <span>{{ connected ? '本机服务已连接' : '连接已断开' }}</span>
      </footer>
      <div class="shade" v-if="popup" @click.self="popup=''">
        <section role="dialog" aria-modal="true">
          <button aria-label="关闭" @click="popup=''"><X/></button>
          <h2>{{ popup }}</h2>
          <template v-if="popup==='后台状态'">
            <p>未选择后台生活分支。切换浏览对象不会启动模拟。</p>
            <p>故事时间未启用 · 主动消息 0 条 · 后台请求 0 次</p>
          </template>
          <p v-if="popup==='保存详情'">{{ saveState }}。数据仅保存在本机，可在设置中手动备份。</p>
          <p v-else>尚未接入模型，今天没有产生费用。</p>
        </section>
      </div>
    </div>
  </n-config-provider>
</template>

<script setup lang="ts">
import { computed, nextTick, onMounted, onUnmounted, ref, watch } from 'vue'
import { Plus, KeyRound, Play, Trash2, Server, Feather, ArrowRight } from '@lucide/vue'
import { api, connected, changes } from './service'
import { verification } from './verification'
import { type Entry, type SettingsSection } from './modelSettings'
import './modelSettings.css'

const props=defineProps<{visible:boolean}>()
const emit=defineEmits<{navigate:[section:SettingsSection]}>()
const entries=ref<Entry[]>()
let generation=0
async function refreshReport(){
  if(!props.visible)return
  const current=++generation
  try {
    const data=await api('online/billing')
    if(current===generation) entries.value=data.entries
  } catch { if(current===generation)entries.value=undefined }
}
function status(model:string){
  if(!saved.value)return '保存后核对验证状态'
  if(!entries.value)return '验证记录暂不可用'
  const rows=verification(entries.value,draft.value,model)
  if(!rows.some(r=>r.date))return '未验证'
  const passed=rows.filter(r=>r.ok).length
  return (passed===3?'三项均通过':passed?'部分通过':'尚未通过')+' · '+rows.map(r=>
    r.label+' '+(r.ok?'通过':r.result)+(r.date?' '+r.date+' 用量'+r.usage:'')).join(' · ')
}
watch([()=>props.visible,connected],()=>void refreshReport(),{immediate:true})
watch(()=>props.visible,visible=>{
  if(visible && !dirty.value && !busy.value)void run(()=>load(draft.value.id===empty?undefined:draft.value.id))
})
onMounted(()=>changes.on('onlineTrial',refreshReport))
onUnmounted(()=>changes.off('onlineTrial',refreshReport))

const empty = '00000000-0000-0000-0000-000000000000'
function model() {
  return { modelId:'', context:8192, output:512, temperature:0.7, streaming:false, structured:false,
    usage:false, instructions:'', pricing:'unknown', currency:'CNY',
    inputPrice:null as number|null, outputPrice:null as number|null, cachePrice:null as number|null }
}
function provider() {
  return { id:empty, revision:empty, configured:false,
    spec:{ name:'', address:'', models:[] as ReturnType<typeof model>[] } }
}
type Provider = ReturnType<typeof provider>
type Preset = {code:string,name:string,address:string}
const presets = ref<Preset[]>([])
const found = ref<string[]>([])
const picked = ref<string[]>([])
const filter = ref('')
const selector = ref<HTMLElement>()
const results = computed(()=>found.value.filter(id=>id.toLowerCase().includes(filter.value.trim().toLowerCase())))
const existing = computed(()=>new Set(spec.value.models.map(m=>m.modelId)))
const builtIn = computed(()=>presets.value.find(p=>p.address===original.value.spec.address))
function linked(p:Preset) { return list.value.find(x=>x.spec.address===p.address) }
function choose(p:Preset) {
  const stored=linked(p)
  if (!stored) {
    if (list.value.some(x=>x.spec.name.toLowerCase()===p.name.toLowerCase())) {
      error.value='已有同名自定义供应商，请先修改原配置名称。'
      return
    }
    credential(p.code)
    return
  }
  select(stored.id)
  if (!stored.configured) credential('set')
}
function addSelected() {
  if (!saved.value || !picked.value.length || spec.value.models.length+picked.value.length>100) return
  for (const id of picked.value) {
    if (!existing.value.has(id)) spec.value.models.push({...model(),modelId:id})
  }
  save()
}
const list = ref<Provider[]>([])
const draft = ref(provider())
const original = computed(() => list.value.find(p => p.id===draft.value.id) ?? provider())
const dirty = computed(() => JSON.stringify(draft.value.spec)!==JSON.stringify(original.value.spec))
const saved = computed(() => !dirty.value && draft.value.id!==empty)
const spec = computed(() => draft.value.spec)
const setup = computed(()=>{
  if(dirty.value)return '保存当前修改后，再到在线调用设置预算和试聊。'
  if(!saved.value)return '选择内置服务，或填写自定义名称和 HTTPS 地址后保存。'
  if(!draft.value.configured)return '请先为此服务设置本机密钥。'
  if(!spec.value.models.length)return '请添加一个聊天模型，核对计价方式后保存。'
  if(spec.value.models.every(m=>m.pricing==='unknown'))return '模型价格未知，请核对一个模型的价格或保守上限。'
  return '已配置密钥和模型价格。请到在线调用核对限额与接收服务。'
})
const message = ref('')
const error = ref('')
const busy = ref(false)
const removing = ref(false)
const bridge = (window as any).chrome?.webview

function select(id:string) {
  found.value=[]
  picked.value=[]
  filter.value=''
  draft.value = JSON.parse(JSON.stringify(list.value.find(p=>p.id===id) ?? provider()))
  removing.value = false
  error.value = message.value = ''
}
async function run(action:()=>Promise<void>) {
  if (busy.value) return
  busy.value = true
  message.value = error.value = ''
  try { await action() }
  catch (e) { error.value = e instanceof Error ? e.message : '操作失败，请刷新核对。' }
  finally { busy.value = false }
}
async function load(id?:string) {
  list.value = await api('providers')
  select(id ?? list.value[0]?.id ?? empty)
}
function save() {
  void run(async () => {
    const {id,revision,spec} = draft.value
    const result = await api('providers',{id,revision,spec})
    await load(result.id)
    message.value = '配置已保存到本机。'
  })
}
function remove() {
  void run(async () => {
    const {id,revision} = draft.value
    await api('providers/delete',{id,revision})
    await load()
    message.value = '已删除供应商。'
  })
}
function simulate() {
  void run(async () => {
    const {id,revision} = draft.value
    message.value = (await api('providers/simulate',{id,revision})).message
  })
}
function credential(action:string) {
  if (!bridge) { error.value='请从桌面应用打开凭据窗口。'; return }
  message.value='正在处理，请在原生窗口核对目标。获取列表最多等待 15 秒。'
  error.value=''
  busy.value = true
  bridge.postMessage(['credential',draft.value.id,draft.value.revision,action].join(':'))
}
function received(e:MessageEvent) {
  if (!busy.value || typeof e.data?.message!=='string') return
  busy.value = false
  void run(async () => {
    const {id,revision,models,message:status}=e.data
    if (id) await load(id)
    if (models && draft.value.revision===revision) {
      found.value=models
      await nextTick()
      selector.value?.scrollIntoView({block:'center'})
    }
    message.value=status
  })
}
onMounted(() => {
  bridge?.addEventListener('message',received)
  void run(async()=>{ presets.value=await api('providers/presets'); await load() })
})
onUnmounted(() => bridge?.removeEventListener('message',received))
watch(connected, ok => { if (ok && !dirty.value) void run(()=>load(draft.value.id)) })
watch(spec, () => { message.value=error.value=''; removing.value=false }, {deep:true,flush:'sync'})
</script>

<template>
  <section class="providers model-settings">
    <h2>模型供应商</h2>
    <div class="panel row">
      <div>
        <b class="local">本地示例 · 不扣费</b>
        <p>用固定回复体验试聊，无需配置模型或密钥。</p>
      </div>
      <button class="end" :class="{primary:!list.length&&!dirty}" data-local-path :disabled="busy||dirty" @click="emit('navigate','agents')"><Feather/>去本地试聊</button>
    </div>
    <fieldset :disabled="busy || !connected">
      <div class="row">
        <h3>接入在线服务</h3><b class="risk">真实调用可能计费</b>
        <button class="link end" data-online-path :disabled="dirty" @click="emit('navigate','online')">在线预算与试聊<ArrowRight/></button>
      </div>
      <p>{{setup}}</p>
      <p>密钥只在 Windows 窗口录入。联网获取列表会向选定服务发出鉴权请求，不发送作品。在线试聊另行确认。</p>
      <div class="presets">
        <button v-for="p in presets" :key="p.code" :data-preset="p.code" :disabled="dirty"
          :title="p.address" :aria-pressed="draft.id===linked(p)?.id" @click="choose(p)">
          <b>{{p.name}}</b><span>{{linked(p)?.configured?'已配置':p.code==='kimi'?'国内站':'设置密钥'}}</span>
        </button>
      </div>
      <div class="row">
        <select aria-label="选择供应商" :value="draft.id" :disabled="dirty"
          @change="select(($event.target as HTMLSelectElement).value)">
          <option :value="empty">新供应商</option>
          <option v-for="p in list" :key="p.id" :value="p.id">{{ p.spec.name }}</option>
        </select>
        <button :disabled="dirty" @click="select(empty)"><Plus/>自定义供应商</button>
        <button @click="run(()=>load(draft.id))">{{dirty?'放弃更改并刷新':'刷新'}}</button>
      </div>
      <form autocomplete="off" @submit.prevent="save">
        <div class="group">
          <div v-if="builtIn && original.spec.name===builtIn.name" class="row"><strong>{{builtIn.name}}</strong>{{spec.address}}</div>
          <div v-else class="grid">
            <label>供应商名称<input data-name v-model.trim="spec.name" required maxlength="60" placeholder="例如，测试服务"></label>
            <label>服务根地址<input data-address v-model.trim="spec.address" required type="url" maxlength="512" placeholder="https://example.com/v1"></label>
          </div>
          <p v-if="saved">配置版本 {{draft.revision}}</p>
          <p v-else>配置随备份保存。请勿在地址或其他配置中填写密钥。</p>
          <p v-if="draft.configured && spec.address!==original.spec.address" role="alert">保存新地址后将移除旧凭据，请重新配置。</p>
          <div class="row">
            <span>{{draft.configured?'本机已配置凭据':'未配置凭据'}}</span>
            <button type="button" data-key :disabled="!saved" @click="credential('set')"><KeyRound/>{{draft.configured?'更换':'设置'}}密钥</button>
            <button type="button" data-fetch v-if="builtIn && draft.configured" :disabled="!saved" @click="credential('fetch')">联网获取模型</button>
            <button type="button" v-if="draft.configured" :disabled="!saved" @click="credential('clear')">移除密钥</button>
          </div>
          <p>{{builtIn?'仅向上述官方地址发送密钥。':'保存供应商后可在 Windows 窗口录入。'}}密钥不随备份迁移。</p>
        </div>
        <div v-if="found.length && saved" ref="selector" class="panel">
          <div class="row"><b>可选模型 · {{results.length}} / {{found.length}}</b>
            <input data-filter type="text" v-model="filter" aria-label="筛选模型" placeholder="筛选模型 ID" @keydown.enter="!$event.isComposing&&$event.preventDefault()">
          </div>
          <p>列表可能包含非聊天模型。能力与价格仍需核对，已有配置不会被覆盖。</p>
          <div class="matches">
            <label v-for="id in results" :key="id">
              <input v-if="existing.has(id)" type="checkbox" checked disabled>
              <input v-else type="checkbox" v-model="picked" :value="id" :disabled="!picked.includes(id)&&picked.length+spec.models.length>=100">
              {{id}} {{existing.has(id)?'· 已添加':''}}
            </label>
            <p v-if="!results.length">没有匹配的模型，可修改关键词或手动添加。</p>
          </div>
          <p v-if="picked.length+spec.models.length>=100" role="alert">每家最多 100 个模型。移除已有模型或取消勾选后可重新选择。</p>
          <button data-import type="button" class="primary" :disabled="!picked.length" @click="addSelected">添加并保存所选模型（{{picked.length}}）</button>
        </div>
        <div class="row"><h3>模型 · {{spec.models.length}}</h3>
          <button type="button" data-add :disabled="spec.models.length>=100" @click="spec.models.push(model())"><Plus/>添加模型</button>
        </div>
        <article v-for="(m,i) in spec.models" :key="i" class="group stack">
          <div class="row">
            <b class="row"><Server/>模型 {{i+1}}</b>
            <button class="end" type="button" :aria-label="'移除模型 '+(m.modelId||i+1)" @click="spec.models.splice(i,1)"><Trash2/>移除</button>
          </div>
          <small data-verification>{{status(m.modelId)}}</small>
          <div class="grid">
            <label>模型 ID<input data-model v-model.trim="m.modelId" required maxlength="160" placeholder="模型标识"></label>
            <label>计价方式<select v-model="m.pricing" @change="m.inputPrice=m.outputPrice=m.cachePrice=null">
              <option value="unknown">未知价</option><option value="free">明确零价</option>
              <option value="priced">已知单价</option><option value="ceiling">保守单价上限</option>
            </select></label>
            <label>每百万 Token 币种<select v-model="m.currency"><option>CNY</option><option>USD</option></select></label>
            <template v-if="['priced','ceiling'].includes(m.pricing)">
              <label>输入单价<input type="number" min="0" max="100000000" step="0.00000001" required v-model.number="m.inputPrice"></label>
              <label>输出单价<input type="number" min="0" max="100000000" step="0.00000001" required v-model.number="m.outputPrice"></label>
              <label>缓存命中单价（可选）<input type="number" min="0" max="100000000" step="0.00000001" :value="m.cachePrice"
                @input="m.cachePrice=($event.target as HTMLInputElement).value===''?null:Number(($event.target as HTMLInputElement).value)"></label>
            </template>
          </div>
          <p v-if="m.pricing==='unknown'" class="risk">未知价可先保存，核实计价方式后才能试算或在线调用。</p>
          <p v-else-if="m.pricing!=='free'">每百万 Token 的单价为 0 到 100000000，最多 8 位小数。全部免费请选「明确零价」。</p>
          <label>模型输出上限（Token）<input type="number" min="1" :max="m.context-1" required v-model.number="m.output"></label>
          <p v-if="m.output<1||m.output>=m.context||!Number.isInteger(m.output)" role="alert">输出上限须为整数，至少 1 Token，少于上下文 {{m.context}} Token。</p>
          <details>
            <summary>高级设置 · 上下文 {{m.context}} Token · 温度 {{m.temperature}} · 能力声明与说明</summary>
            <div class="stack">
              <div class="grid">
                <label>温度（0 到 2）<input type="number" min="0" max="2" step="any" required v-model.number="m.temperature"></label>
                <label>上下文长度（2 到 100000000 Token）<input type="number" min="2" max="100000000" required v-model.number="m.context"></label>
              </div>
              <div class="row">声明能力
                <label><input type="checkbox" v-model="m.streaming">流式</label>
                <label><input type="checkbox" v-model="m.structured">结构化输出</label>
                <label><input type="checkbox" v-model="m.usage">返回用量</label>
              </div>
              <label>内置指令说明<input maxlength="2000" v-model="m.instructions" placeholder="可选，记录服务限制"></label>
            </div>
          </details>
        </article>
        <div class="actions">
          <p v-if="dirty">配置尚未保存，离开设置前请先保存。</p>
          <p v-if="error" role="alert">{{error}}</p><p v-if="message" role="status">{{message}}</p>
          <div v-if="removing" class="row">
            删除该供应商、模型和本机凭据？
            <button type="button" @click="removing=false">取消</button><button type="button" class="danger" data-confirm @click="remove">确认删除</button>
          </div>
          <div v-else class="row">
            <button class="primary" data-save :disabled="!dirty">保存配置</button>
            <button type="button" data-simulate :disabled="!saved" @click="simulate"><Play/>模拟测试 · 不扣费</button>
            <button type="button" class="danger end" data-delete :disabled="!saved" @click="removing=true">删除供应商</button>
          </div>
        </div>
      </form>
    </fieldset>
  </section>
</template>

<style scoped>
.providers>.panel p { margin:4px 0 0 }
.presets { display:grid; grid-template-columns:repeat(auto-fit,minmax(min(110px,100%),1fr)); gap:8px; margin:16px 0 }
.presets button { display:grid; gap:4px; justify-content:start; text-align:left; padding:12px }
.presets span { font-size:13px; color:var(--secondary) }
.matches { display:grid; gap:8px; margin:12px 0; max-height:240px; overflow:auto }
.matches label { padding:6px }
small { font-size:13px; color:var(--accent) }
.actions { position:sticky; bottom:0; background:var(--canvas); padding:12px 0; border-top:1px solid var(--line); margin-top:12px }
.actions p { margin:0 0 10px }
@media(max-height:530px) { .actions { position:static } }
</style>

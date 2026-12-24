<script setup lang="ts">
import { computed, nextTick, ref, watch } from 'vue'
import { Check, Plus, Shirt } from '@lucide/vue'
import { api, connected } from './service'
import { portrait, type Look } from './looks'
import ImageField from './ImageField.vue'
import ZoomImage from './ZoomImage.vue'

const props=defineProps<{id:string;branch?:string;name:string;scope:string;revision:string;items:Look[];parent?:Look;readonly?:boolean}>()
const emit=defineEmits<{saved:[]}>()
const active=computed(()=>props.items[0])
const dialog=ref<HTMLDialogElement>(), busy=ref(false), uploading=ref(0), error=ref('')
const draft=ref<{slot?:string;name:string;description:string;avatar:string|null;portrait:string|null;album:string[]}>()
const pending=ref<{operationId:string;revision:string;mode:string;otherId?:string}>()
const preview=computed(()=>pending.value?.mode==='choose'?props.items.find(l=>l.version.id===pending.value?.otherId):undefined)
const shown=computed(()=>preview.value??active.value)
watch(()=>props.revision,()=>{
  if(pending.value?.mode==='choose')close()
})
function count(value:boolean) {uploading.value+=value?1:-1}
async function edit(mode:string,look?:Look) {
  error.value=''
  pending.value={operationId:crypto.randomUUID(),revision:props.revision,mode,otherId:look?.version.id}
  const v=look?.version
  draft.value={slot:v?.slot,name:v?.name??'',description:v?.description??'',avatar:v?.avatar??null,
    portrait:v?.portrait??null,album:[...look?.album??[]]}
  await nextTick()
  if(mode!=='choose')dialog.value?.showModal()
}
function close() {
  if(busy.value || uploading.value) return
  dialog.value?.close()
  pending.value=undefined
  draft.value=undefined
}
async function save() {
  if(!pending.value || busy.value || uploading.value || props.readonly || !connected.value) return
  busy.value=true
  try {
    await api('people',{...pending.value,action:'look',id:props.id,branchId:props.branch,
      outfit:pending.value.mode==='edit'?draft.value:undefined})
    busy.value=false
    close()
    emit('saved')
  } catch(e) {error.value=e instanceof TypeError?'结果未知，请重试原操作。':(e as Error).message}
  finally {busy.value=false}
}
</script>
<template>
  <div class="wardrobe" @keydown.esc="preview && close()">
    <ZoomImage v-if="portrait(shown)" class="hero" full :id="portrait(shown)!" :title="name+'的立绘'"/>
    <div class="hero blank" v-else><span>{{Array.from(name)[0]}}</span></div>
    <div class="looks">
      <div class="strip">
        <button v-for="item in items" :key="item.version.id" :title="item.version.name" :aria-pressed="shown===item"
          :disabled="busy || readonly" data-switch @click="active===item?(preview?close():edit('edit',item)):edit('choose',item)">
          <img v-if="portrait(item)" :src="'/api/images/'+portrait(item)+'?small=true'" alt=""/>
          <span :class="{captionOnly:portrait(item)}">{{item.version.name}}</span>
          <Check v-if="active===item"/>
        </button>
        <div class="outfit">
          <b>{{shown?.version.name??'还没有外观'}}</b>
          <small v-if="active">{{preview?'预览中':'当前外观'}} · 共 {{items.length}} 套</small>
        </div>
        <button v-if="!readonly && !preview" data-add-look @click="edit('edit')"><Plus/>新外观</button>
      </div>
      <div v-if="preview" class="try-on" data-try-on>
        <p>{{scope}} · 预览「{{preview.version.name}}」，尚未更换。只更改当前{{branch?'分支身份':'角色'}}，保留原有记录。</p>
        <p v-if="error" role="alert">{{error}}</p>
        <div class="actions">
          <button data-cancel-look :disabled="busy" @click="close">取消预览</button>
          <button class="primary" data-save-look :disabled="busy || !connected || readonly" @click="save">使用此外观</button>
        </div>
      </div>
      <div v-else class="actions">
        <small v-if="active">外观第 {{active.version.number}} 版{{branch?' · 分支独立':''}}</small>
        <button v-if="active && !readonly" data-edit-look @click="edit('edit',active)"><Shirt/>编辑</button>
        <button v-if="parent && !readonly" @click="edit('default',parent)">应用{{branch?'世界':'原型'}}默认</button>
      </div>
      <p v-if="shown?.version.description">{{shown.version.description}}</p>
      <div v-if="shown?.album.length" class="strip">
        <ZoomImage v-for="id in shown.album" :key="id" :id="id" title="相册参考图"/>
      </div>
    </div>
    <dialog ref="dialog" @cancel.prevent="close" aria-label="管理外观">
      <form v-if="pending && draft && !preview" @submit.prevent="save">
        <fieldset :disabled="busy">
          <h2>{{name}} · {{pending.mode==='edit'?'编辑外观':'确认换装'}}</h2>
          <small>{{scope}} · 仅更改当前{{branch?'分支身份':'角色'}}的展示。保留历史形象和其他资料。</small>
          <template v-if="pending.mode==='edit'">
            <input data-look-name required v-model="draft.name" maxlength="80" placeholder="外观名称，如 月下白衣" aria-label="外观名称"/>
            <ImageField v-model="draft.portrait" label="立绘" @busy="count"/>
            <ImageField v-model="draft.avatar" label="头像" @busy="count"/>
            <textarea v-model="draft.description" maxlength="6000" aria-label="外观描述" placeholder="外观描述（选填）"/>
            <ImageField multiple label="相册参考图" @busy="count" @add="id=>{if(!draft!.album.includes(id))draft!.album.push(id)}"/>
            <div v-for="(id,n) in draft.album" :key="id" class="actions">
              <ZoomImage :id="id" title="相册图片"/>
              <button type="button" @click="draft.portrait=id">设为立绘</button>
              <button type="button" @click="draft.avatar=id">设为头像</button>
              <button type="button" @click="draft.album.splice(n,1)">移除</button>
            </div>
          </template>
          <template v-else>
            <ZoomImage v-if="draft.portrait || draft.avatar" :id="(draft.portrait || draft.avatar)!" :title="draft.name"/>
            <strong>{{draft.name}}</strong><p>复制当前默认外观。以后上一级的换装不会自动跟随。</p><p>{{draft.description}}</p>
          </template>
          <strong v-if="error" role="alert">{{error}}</strong>
          <div class="actions"><button type="button" @click="close">取消</button>
            <button class="primary" data-save-look :disabled="!!uploading || !connected">{{pending.mode==='edit'?'保存并使用':'确认使用'}}</button></div>
        </fieldset>
      </form>
    </dialog>
  </div>
</template>
<style scoped src="./people.css"></style>
<style scoped>
.wardrobe {min-width:0;grid-column:1;grid-row:1/3;align-self:start;position:sticky;top:16px}
.wardrobe:has(.looks>p),.wardrobe:has(.looks>.strip:nth-of-type(3)),.wardrobe:has(.try-on) {position:static}
.wardrobe :deep(.hero) {width:100%;height:auto;aspect-ratio:.895;max-height:clamp(300px,calc(100dvh - 310px),720px);
  border-radius:14px;background:radial-gradient(ellipse at 35% 20%,#504171,#202338 64%,#171827)}
.wardrobe :deep(.hero img) {object-fit:contain}
.hero.blank {display:flex;align-items:center;justify-content:center;position:relative;overflow:hidden;max-height:340px}
.blank::before {content:'';position:absolute;inset:0;background:url('./horizon.svg') center bottom /100% auto no-repeat;opacity:.42}
.blank span {font:52px SimSun,serif;border:1px solid #c3abfd88;box-shadow:0 0 60px #b68aff38;border-radius:50%;padding:24px;color:#ece1ff}
.looks {min-width:0}
.strip,.actions {display:flex;gap:9px;align-items:center;flex-wrap:wrap}
.strip {margin-top:14px}
.strip [data-switch] {position:relative;border:2px solid transparent;border-radius:10px;width:clamp(54px,5.3vw,76px);aspect-ratio:1.17;padding:3px;justify-content:center;overflow:hidden;flex:none;background:transparent}
.strip [data-switch][aria-pressed=true] {border-color:var(--accent)}
.strip img {height:100%;width:100%;object-fit:cover;object-position:50% 25%;border-radius:6px}
.strip [data-switch] svg {position:absolute;bottom:2px;right:2px;padding:2px;background:var(--action);color:var(--on-action);stroke-width:2.5;border-radius:5px}
.strip span {font-size:13px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.strip .captionOnly {position:absolute;inset:auto auto 0 0;clip-path:inset(100%);width:1px;height:1px}
.strip [data-add-look] {margin-left:auto;font-size:13px;padding:8px 5px;gap:5px}
.outfit {display:grid;gap:6px;min-width:0;flex:1 0 95px}
.outfit b {font-size:15px}
.actions {gap:4px;margin-top:8px}
.actions button:not(.primary) {padding:8px;font-size:13px;gap:4px}
.actions small {margin-right:auto}
.try-on {border-radius:10px;background:var(--raised);padding:10px 16px;margin-top:10px}
.try-on p {margin:0}
.try-on .actions {justify-content:flex-end}
fieldset>.actions:last-child {position:sticky;bottom:-22px;background:var(--base);justify-content:flex-end;padding:10px 0}
@container(max-width:840px){
  .wardrobe {grid-row:2;position:static;display:flex;flex-wrap:wrap;gap:16px;align-items:center}
  .wardrobe :deep(.hero) {width:clamp(210px,32cqw,260px);max-height:31vh;aspect-ratio:1.15}
  .looks {flex:1 1 170px}
  .strip {margin-top:5px;gap:6px}
  .outfit {order:-1;flex:1 0 100%}
}
@container(max-width:480px){
  .wardrobe :deep(.hero) {width:100%;max-height:170px}
  .wardrobe .hero.blank {display:none}
  .outfit {display:flex;flex-wrap:wrap;align-items:center}
}
</style>

<script setup lang="ts">
import { computed, nextTick, ref } from 'vue'
import { Plus, Shirt } from '@lucide/vue'
import { api } from './service'
import { portrait, type Look } from './looks'
import ImageField from './ImageField.vue'
import ZoomImage from './ZoomImage.vue'

const props=defineProps<{id:string;branch?:string;name:string;revision:string;items:Look[];parent?:Look;readonly?:boolean}>()
const emit=defineEmits<{saved:[]}>()
const active=computed(()=>props.items[0])
const dialog=ref<HTMLDialogElement>(), busy=ref(false), uploading=ref(0), error=ref('')
const draft=ref<{slot?:string;name:string;description:string;avatar:string|null;portrait:string|null;album:string[]}>()
const pending=ref<{operationId:string;revision:string;mode:string;otherId?:string}>()
function count(value:boolean) {uploading.value+=value?1:-1}
async function edit(mode:string,look?:Look) {
  error.value=''
  pending.value={operationId:crypto.randomUUID(),revision:props.revision,mode,otherId:look?.version.id}
  const v=look?.version
  draft.value={slot:v?.slot,name:v?.name??'',description:v?.description??'',avatar:v?.avatar??null,
    portrait:v?.portrait??null,album:[...look?.album??[]]}
  await nextTick()
  dialog.value?.showModal()
}
function close() {
  if(busy.value || uploading.value) return
  dialog.value?.close()
  pending.value=undefined
  draft.value=undefined
}
async function save() {
  if(!pending.value || busy.value || uploading.value) return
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
  <div class="wardrobe">
    <ZoomImage v-if="portrait(active)" class="hero" full :id="portrait(active)!" :title="name+'的立绘'"/>
    <div class="hero blank" v-else><span>{{Array.from(name)[0]}}</span><small>{{name}}</small></div>
    <div class="strip">
      <button v-for="item in items" :key="item.version.id" :title="item.version.name" :aria-pressed="active===item"
        :disabled="readonly" data-switch @click="edit(active===item?'edit':'choose',item)">
        <img v-if="portrait(item)" :src="'/api/images/'+portrait(item)+'?small=true'" alt=""/>
        <span>{{ item.version.name }}</span>
      </button>
      <button v-if="!readonly" data-add-look @click="edit('edit')"><Plus/>新外观</button>
    </div>
    <div class="actions">
      <small>{{active?active.version.name+' · 外观记录 '+active.version.number:'还没有外观'}}</small>
      <button v-if="active && !readonly" data-edit-look @click="edit('edit',active)"><Shirt :size="16"/>编辑</button>
      <button v-if="parent && !readonly" @click="edit('default',parent)">应用{{branch?'世界':'原型'}}默认</button>
    </div>
    <p v-if="active?.version.description">{{active.version.description}}</p>
    <div v-if="active?.album.length" class="strip">
      <ZoomImage v-for="id in active.album" :key="id" :id="id" title="相册参考图"/>
    </div>
    <dialog ref="dialog" @cancel.prevent="close" aria-label="管理外观">
      <form v-if="pending && draft" @submit.prevent="save">
        <fieldset :disabled="busy">
          <h2>{{name}} · {{pending.mode==='edit'?'编辑外观':'确认换装'}}</h2>
          <small>仅更改当前{{branch?'分支实例':'角色'}}的展示。保留历史形象和其他资料。</small>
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
            <strong>{{draft.name}}</strong><p>{{draft.description}}</p>
          </template>
          <strong v-if="error" role="alert">{{error}}</strong>
          <div class="actions"><button type="button" @click="close">取消</button>
            <button class="primary" data-save-look :disabled="!!uploading">{{pending.mode==='edit'?'保存并使用':'确认使用'}}</button></div>
        </fieldset>
      </form>
    </dialog>
  </div>
</template>
<style scoped src="./people.css"></style>
<style scoped>
.wardrobe {min-width:0}
.wardrobe :deep(.hero) {width:100%;height:clamp(285px,calc(100vh - 400px),660px);border-radius:14px;background:radial-gradient(ellipse at 35% 20%,#504171,#202338 64%,#171827)}
.wardrobe :deep(.hero img) {object-fit:contain}
.blank {display:flex;align-items:center;justify-content:center;flex-direction:column;gap:20px;position:relative;overflow:hidden}
.blank::before {content:'';position:absolute;inset:0;background:url('./horizon.svg') center bottom /100% auto no-repeat;opacity:.42}
.blank span {font:52px SimSun,serif;border:1px solid #c3abfd88;box-shadow:0 0 60px #b68aff38;border-radius:50%;padding:24px;color:#ece1ff}
.strip,.actions {display:flex;gap:9px;margin:12px 0;align-items:center;overflow-x:auto}
.strip button {position:relative;background:#202131;border:1px solid #3f4058;height:76px;min-width:76px;padding:0;overflow:hidden;justify-content:center;flex-direction:column;gap:2px}
.strip button[aria-pressed=true] {border:2px solid #bd9aff}
.strip img {position:absolute;inset:0;height:100%;width:100%;object-fit:cover;object-position:50% 25%}
.strip span {position:absolute;bottom:0;padding:10px 3px 4px;width:100%;background:linear-gradient(transparent,#090717e0);color:#fff;font-size:12px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.actions {flex-wrap:wrap;gap:4px}
.actions small {margin-right:auto}
fieldset>.actions:last-child {position:sticky;bottom:-22px;background:#1b1e2a;justify-content:flex-end;padding:10px 0}
</style>

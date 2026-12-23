<script setup lang="ts">
import { ref } from 'vue'
import { ImagePlus } from '@lucide/vue'
import ZoomImage from './ZoomImage.vue'
const props=defineProps<{label:string;multiple?:boolean}>()
const model=defineModel<string|null>({default:null})
const emit=defineEmits<{busy:[value:boolean];add:[id:string]}>()
const picker=ref<HTMLInputElement>(), busy=ref(false), error=ref(''), over=ref(false)
async function upload(files?:FileList|null) {
  over.value=false
  if (!files?.length || busy.value || picker.value?.matches(':disabled')) return
  const batch=Array.from(files)
  if(picker.value) picker.value.value=''
  error.value=''
  if(!props.multiple && batch.length>1){error.value='请一次选择一张图片。';return}
  busy.value=true
  emit('busy',true)
  try {
    for(const file of batch) {
      if(file.size>30*1024*1024) throw new Error('单张图片不能超过 30 MB。')
      const response=await fetch('/api/images',{method:'POST',headers:{'Content-Type':'application/octet-stream'},body:file})
      const result=await response.json()
      if(!response.ok) throw new Error(result.error || '导入失败')
      if(props.multiple) emit('add',result.id)
      else model.value=result.id
    }
  } catch(e) {
    error.value=e instanceof TypeError || e instanceof SyntaxError?'导入中断，请重新选择。':(e as Error).message
  } finally {busy.value=false;emit('busy',false)}
}
</script>
<template>
  <div class="image-field" tabindex="0" :class="{over}" @dragover.prevent="over=true" @dragleave="over=false"
    @drop.stop.prevent="upload($event.dataTransfer?.files)" @paste.stop.prevent="upload($event.clipboardData?.files)">
    <ZoomImage v-if="model" :id="model" :title="label"/>
    <div>
      <input hidden type="file" ref="picker" accept="image/png,image/jpeg,image/webp" :multiple="multiple"
        @change="upload(picker?.files)" :aria-label="label"/>
      <button type="button" :disabled="busy" @click="picker?.click()"><ImagePlus :size="17"/>{{ busy?'复制中…':(model?'更换':'添加')+label }}</button>
      <button type="button" v-if="model" :disabled="busy" @click="model=null">移除</button>
      <small>选择、拖放或点此处按 Ctrl+V 粘贴</small>
      <small>静态 PNG / JPEG / WebP · 30 MB · 单边 8192 · 4000 万像素</small>
      <small>复制到本机，不随文字请求发送</small>
      <strong role="alert" v-if="error">{{ error }}</strong>
    </div>
  </div>
</template>
<style scoped>
.image-field {display:flex;align-items:center;gap:12px;border:1px dashed #514a68;border-radius:12px;padding:10px;background:#151724;min-width:0}
.image-field.over,.image-field:focus-within {border-color:#c2a6ff;background:#26223a}
.image-field div {flex:1;min-width:0}
.image-field button {display:inline-flex;color:#d6c2ff;padding:5px}
.image-field small {display:block;font-size:12px;line-height:1.7;color:#a8aac2}
.image-field strong {color:#ffbd91}
</style>

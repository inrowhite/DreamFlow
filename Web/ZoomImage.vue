<script setup lang="ts">
import { ref, watch } from 'vue'
defineOptions({inheritAttrs:false})
const props=defineProps<{id:string;title:string;full?:boolean}>()
const viewer=ref<HTMLDialogElement>(), open=ref(false), zoom=ref(false), failed=ref(false)
watch(()=>props.id,()=>{failed.value=false;viewer.value?.close()})
</script>
<template>
  <button type="button" class="art" v-bind="$attrs" :aria-label="'查看'+title" @click="open=true;zoom=false;viewer?.showModal()">
    <span v-if="failed">图片不可用</span>
    <img v-else loading="lazy" :src="'/api/images/'+id+(full?'':'?small=true')" :alt="title" @error="failed=true"/>
  </button>
  <dialog ref="viewer" @close="open=false" class="lightbox" @click.self="viewer?.close()">
    <div><button type="button" @click="zoom=!zoom">{{zoom?'适应窗口':'查看原大'}}</button>
      <button type="button" @click="viewer?.close()">关闭</button></div>
    <section><span v-if="failed">原图缺失或损坏，请核对本机资料或备份。</span>
      <img v-else-if="open" @error="failed=true" :class="{zoom}" :src="'/api/images/'+id" :alt="title" @click="zoom=!zoom"/></section>
  </dialog>
</template>
<style scoped>
.art {display:grid;grid-template:100% / 100%;place-items:center;width:74px;height:82px;background:#10121e;color:#ccc2ea;overflow:hidden;padding:0;border-radius:10px}
.art img {width:100%;height:100%;min-width:0;min-height:0;object-fit:cover;object-position:50% 28%}
.lightbox {border:1px solid #514766;background:#0d0e17;border-radius:14px;width:92vw;height:90vh;padding:0;color:white}
.lightbox::backdrop {background:#070812de}
.lightbox div {display:flex;justify-content:flex-end;padding:6px}
.lightbox section {height:calc(100% - 54px);overflow:auto}
.lightbox img {width:100%;height:100%;object-fit:contain;cursor:zoom-in}
.lightbox .zoom {width:auto;height:auto;min-width:100%;min-height:100%;cursor:zoom-out}
</style>

<script setup lang="ts">
import { ref } from 'vue'
import { api } from './service'
import ZoomImage from './ZoomImage.vue'
const items=ref<string[]>(), selected=ref(''), error=ref('')
async function review(remove=false) {
  error.value=''
  try {
    if(remove && selected.value) await api('images/unused/'+selected.value+'/remove',{})
    selected.value=''
    items.value=await api('images/unused')
  } catch(e){error.value=(e as Error).message}
}
</script>
<template>
  <details @toggle="selected=''"><summary>本机图片管理</summary>
    <p>保留所有历史引用。可手动清理未用于任何版本的原图，清理后无法撤销。</p>
    <button @click="review()">核对无引用图片</button>
    <p v-if="items && !items.length">没有可清理的图片</p>
    <div v-for="id in items" :key="id"><ZoomImage :id="id" title="未使用的原图"/>
      <button v-if="id!==selected" @click="selected=id">清理这张</button>
      <template v-else><button @click="selected=''">取消</button><button @click="review(true)">确认永久删除原图</button></template>
    </div>
    <p v-if="error" role="alert">{{error}}</p>
  </details>
</template>
<style scoped>
details {margin:20px 0;color:#c9bafa} summary {cursor:pointer} div {display:flex;align-items:center;gap:10px;margin:10px 0}
</style>

<script setup lang="ts">
import { defineStore } from 'pinia'
import { NConfigProvider, darkTheme, NEmpty } from 'naive-ui'

import { ref } from 'vue'
import { NButton } from 'naive-ui'
import { api, directory, connect, connected, problem } from './service'
const feedback = ref('')
async function backup() {
  try { feedback.value = '已校验备份 ' + (await api('backup', {})).name }
  catch { feedback.value = '备份失败，请检查目录权限和剩余空间。' }
}
void connect()
const workspace = defineStore('workspace', { state: () => ({ name: '世界' }) })()
</script>

<template>
  <n-config-provider :theme="darkTheme">
    <main :data-ready="connected || undefined">{{ problem }}
      <h1>DreamFlow · {{ workspace.name }}</h1>
      <p>数据目录 {{ directory }}</p>
      <n-button data-backup @click="backup">立即备份</n-button> {{ feedback }}
      <n-empty description="尚未创建世界" />
    </main>
  </n-config-provider>
</template>

<style>
main { padding: 4rem; font-family: "Microsoft YaHei UI", sans-serif; }
h1 { color: #a78bfa; }
</style>

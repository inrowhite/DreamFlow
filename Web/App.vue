<script setup lang="ts">
import { defineStore } from 'pinia'
import { NConfigProvider, darkTheme, NEmpty } from 'naive-ui'

import { connect, connected, problem } from './service'
void connect()
const workspace = defineStore('workspace', { state: () => ({ name: '世界' }) })()
</script>

<template>
  <n-config-provider :theme="darkTheme">
    <main :data-ready="connected || undefined">{{ problem }}
      <h1>DreamFlow · {{ workspace.name }}</h1>
      <n-empty description="尚未创建世界" />
    </main>
  </n-config-provider>
</template>

<style>
main { padding: 4rem; font-family: "Microsoft YaHei UI", sans-serif; }
h1 { color: #a78bfa; }
</style>

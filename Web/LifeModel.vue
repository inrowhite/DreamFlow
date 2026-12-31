<script setup lang="ts">
import {demoTarget,sameTarget,type GroupTarget} from './chat'
import type {ModelChoice} from './life'
defineProps<{models:ModelChoice[];label:string}>()
const target=defineModel<GroupTarget|null>({required:true})
</script>
<template>
  <label>{{label}}
    <select v-model="target" :data-life-model="label">
      <option :value="null">沿用上级设置</option>
      <option :value="demoTarget">指定本地模拟</option>
      <option v-if="target && !sameTarget(target,demoTarget) && !models.some(m=>sameTarget(m.target,target))"
        :value="target" disabled>{{target.model}} · 目录中不可用</option>
      <option v-for="m in models" :key="m.target.provider+m.target.model" :value="m.target">{{m.name}}</option>
    </select>
  </label>
</template>

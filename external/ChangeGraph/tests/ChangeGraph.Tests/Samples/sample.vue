<script lang="ts">
export interface Order {
  total: number
}
</script>

<script setup lang="ts">
import { ref } from 'vue'

defineProps<{ order: Order }>()
const open = ref(false)

function toggle(on = !open.value) {
  open.value = on
}
</script>

<template>
  <div class="card" @click="toggle()">
    <template v-if="open"><b>{{ order.total }}</b></template>
  </div>
</template>

<style scoped>
.card {
  color: red;
}
</style>

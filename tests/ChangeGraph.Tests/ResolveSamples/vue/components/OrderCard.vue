<script setup lang="ts">
import { computed, ref } from 'vue'
import type { Order } from '../stores/order'

interface Props { order: Order; bigTotal?: boolean; type?: string }
const props = withDefaults(defineProps<Props>(), { bigTotal: false })
const emit = defineEmits<{ pay: [order: Order]; (e: 'close'): void }>()
const open = ref(false)
const text = computed(() => `${props.order.total}`) // => Order.total, Props.order, props

function pay() {
  open.value = true // => open
  emit('pay', props.order) // => Props.order, emit, props
}
</script>

<template>
  <button class="card" :class="{ wide: bigTotal }" @click="pay"> <!-- // => .card, .wide, Props.bigTotal, pay -->
    {{ text }} {{ order.note }} {{ type }} <!-- // => Order.note, Props.order, Props.type, text -->
    <slot v-if="open" :order="order" /> <!-- // => Props.order, open -->
  </button>
</template>

<style scoped>
.card {
  color: v-bind(text); /* => text */
}
.wide {
  width: 100%;
}
</style>

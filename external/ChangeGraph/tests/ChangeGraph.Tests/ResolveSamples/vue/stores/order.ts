import { computed, ref } from 'vue'
import { defineStore } from 'pinia'

export interface Order { id: number; total: number; note?: string }

export const useOrders = defineStore('orders', () => {
  const list = ref<Order[]>([])
  const sum = computed(() => list.value.reduce((n, o) => n + o.total, 0)) // => Order.total
  function add(order: Order) { list.value.push(order) }
  return { list, sum, add }
})

export const useCart = defineStore('cart', {
  state: () => ({ items: [] as Order[], open: false }),
  getters: { first(): Order { return this.items[0] } }, // => none
  actions: { clear() { this.items = [] } },
})

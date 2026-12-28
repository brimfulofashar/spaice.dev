<template>
  <div>
    <p v-for="(line, i) in lines" :key="i" @click="pick(line)">{{ line.note }} {{ order.total }} {{ sum }}</p>
    <order-card :order="order" @pay="pick" /> <!-- // => OrderCard, OrderCard.pay, Props.order -->
  </div>
</template>

<script>
import OrderCard from './OrderCard.vue'
import { useOrders } from '../stores/order'

export default {
  components: { OrderCard },
  props: { order: { type: Object, required: true }, lines: Array },
  emits: ['picked'],
  data() {
    return { chosen: null, store: useOrders() } // => useOrders
  },
  computed: {
    sum() { return this.store.sum }, // => useOrders.sum
  },
  methods: {
    pick(line) {
      this.chosen = line
      this.store.add(line) // => useOrders.add
      this.$emit('picked')
    },
  },
}
</script>

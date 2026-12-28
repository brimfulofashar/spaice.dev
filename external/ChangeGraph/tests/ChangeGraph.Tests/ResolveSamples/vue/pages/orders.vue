<script setup lang="ts">
import { storeToRefs } from 'pinia'
import OrderCard from '@/components/OrderCard.vue'
import OldCard from '@/components/OldCard.vue'
import { useCart, useOrders } from '@/stores/order'

const orders = useOrders() // => useOrders
const { list, sum } = storeToRefs(orders) // => orders, useOrders.list, useOrders.sum
const cart = useCart() // => useCart
</script>

<template>
  <main>
    <h1>{{ sum }} {{ orders.sum }} {{ cart.first.total }}</h1> <!-- // => Order.total, cart, orders, useCart.first, useOrders.sum -->
    <OrderCard v-for="o in list" :key="o.id" :order="o" big-total @pay="orders.add($event)"> <!-- // => Order.id, OrderCard, OrderCard.pay, Props.bigTotal, Props.order, orders, useOrders.add -->
      <template #default="{ order }">{{ order.total }}</template>
    </OrderCard>
    <OldCard :order="orders.list[0]" :lines="list" @picked="cart.clear()" /> <!-- // => OldCard, OldCard.lines, OldCard.order, OldCard.picked, cart, orders, useCart.clear, useOrders.list -->
  </main>
</template>

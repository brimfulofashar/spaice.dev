import { Component, Directive, EventEmitter, Input, Output, computed, input, signal } from '@angular/core'
import { Order } from './order'

@Directive({ selector: '[appTip]' })
export class TipDirective { @Input() appTip = '' }

@Component({
  selector: 'app-card',
  template: `
    <button (click)="pick()" [class.on]="open()">{{ order.total }} {{ label() }}</button> <!-- // => CardComponent.label, CardComponent.open, CardComponent.order, CardComponent.pick, Order.total -->
    @if (order.note; as text) { <i>{{ text }}</i> } <!-- // => CardComponent.order, Order.note -->
  `,
})
export class CardComponent {
  @Input({ required: true }) order!: Order
  @Output() picked = new EventEmitter<Order>()
  size = input(1)
  open = signal(false)
  label = computed(() => `x${this.size()}`) // => CardComponent.size
  pick() {
    this.open.set(true) // => CardComponent.open
    this.picked.emit(this.order) // => CardComponent.order, CardComponent.picked
  }
}

import { Component, inject } from '@angular/core'
import { Order, OrderService } from './order'

@Component({ selector: 'app-list', templateUrl: './list.component.html', styleUrls: ['./list.component.css'] })
export class ListComponent {
  private readonly service = inject(OrderService)
  readonly orders$ = this.service.orders$ // => ListComponent.service, OrderService.orders$
  readonly best$ = this.service.best$ // => ListComponent.service, OrderService.best$
  byId(_: number, order: Order) { return order.id } // => Order.id
  add(order: Order) { this.service.add(order) } // => ListComponent.service, OrderService.add
}

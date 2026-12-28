import { Injectable, Pipe, PipeTransform } from '@angular/core'
import { BehaviorSubject, Observable, map } from 'rxjs'

export interface Order { id: number; total: number; note?: string }

@Injectable({ providedIn: 'root' })
export class OrderService {
  private readonly all = new BehaviorSubject<Order[]>([])
  readonly orders$: Observable<Order[]> = this.all.asObservable() // => OrderService.all
  readonly best$ = this.orders$.pipe(map(all => all[0])) // => OrderService.orders$
  add(order: Order) { this.all.value.push(order) }
}

@Pipe({ name: 'money' })
export class MoneyPipe implements PipeTransform {
  transform(value: number, sign = '$'): string { return sign + value }
}

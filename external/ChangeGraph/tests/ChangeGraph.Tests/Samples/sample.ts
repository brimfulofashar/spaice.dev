// Service module
import { Injectable } from "@angular/core";

export interface User {
  id: number;
  name?: string;
  greet(other: User): string;
  readonly [key: string]: unknown;
}

export type Id = string | number;

export enum Color {
  Red,
  Green = "green",
}

/** Decorated service */
@Injectable({
  providedIn: "root",
})
export class UserService<T extends User = User> implements Disposable {
  private readonly cache = new Map<Id, T>();
  static instances = 0;
  #secret = "x { not a block";

  constructor(private http: HttpClient) {
    UserService.instances++;
  }

  async load(id: Id): Promise<T | undefined> {
    const url = `/users/${id}?q={x}`;
    return this.cache.get(id);
  }

  get size(): number {
    return this.cache.size;
  }

  protected abstract render?(user: T): string;

  handler = (e: Event): void => {
    console.log(e);
  };
}

export namespace Utils {
  export function clamp(x: number, lo: number, hi: number): number {
    return Math.min(hi, Math.max(lo, x));
  }
  export const PI = 3.14;
}

export default function main(): void {
  const s = /\{[^}]*\}/g;
}

declare const VERSION: string;
let counter: number = 0;

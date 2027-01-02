import shop from './shop.js'
export default (bill) => bill.cents
export class Slip {
  constructor (bill) { this.bill = bill }
}
export const later = async bill => { await null; return new Slip(bill).bill.cents }

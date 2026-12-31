function pay(id) {
  return format(id); // => format
}

window.refund = function (id) {
  pay(id); // => pay
};

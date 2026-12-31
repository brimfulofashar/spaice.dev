function confirmPay(n) {
  return confirm(n);
}

window.shop = {
  ask: function (text) {
    return confirm(text);
  }
};

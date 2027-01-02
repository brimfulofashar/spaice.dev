const path = require('path')
const { Order } = require('./shop')

class App {
  get prefix() {
    return '/'
  }

  // the files of the folder are given the app, and this depends on none of them
  run(name) {
    const Command = this.constructor.command(name) // => App.command
    const command = new Command(this)
    return command.exec(new Order())
  }

  static command(name) {
    return require(`./commands/${name}`)
  }

  async routes(name) {
    const folder = path.join(__dirname, 'routes')
    require(path.join(folder, name + '.js'))(this)
    const again = await import(`./commands/${name}.js`)
    new again.default(this)
    const { shown } = require('./routes/shown')
    shown(this) // => shown
  }
}

module.exports = App

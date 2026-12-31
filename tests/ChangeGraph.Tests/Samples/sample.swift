import Foundation

/// A shopping cart.
@MainActor
public final class Cart<Item: Hashable>: ObservableObject {
    @Published private(set) var items: [Item] = []
    let id = UUID()
    static let shared = Cart()

    public init() {}

    convenience init(items: [Item]) {
        self.init()
        self.items = items
    }

    deinit {
        print("gone")
    }

    var count: Int {
        items.count
    }

    func add(_ item: Item) {
        items.append(item)
    }

    subscript(index: Int) -> Item {
        items[index]
    }
}

protocol Payable {
    func pay(amount: Double) async throws -> Bool
    var balance: Double { get }
}

extension Cart: Payable where Item == String {
    func pay(amount: Double) async throws -> Bool {
        let note = """
            { not a block
            """
        return true
    }
    var balance: Double { 0 }
}

struct Line: Codable {
    let sku: String
    var qty = 1
}

enum Status: String {
    case open, paid
    case cancelled = "c"

    var label: String { rawValue }
}

typealias Handler = (Cart<String>) -> Void

func total(of cart: Cart<String>) -> Int {
    cart.count
}

let globalCart = Cart<String>()

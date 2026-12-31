using Shop.Data;

namespace Shop.Controllers;

public class OrdersController : Controller
{
    private readonly IStore _store;

    public OrdersController(IStore store) => _store = store;

    public IActionResult Index()
    {
        return View(_store.All()); // => OrdersController._store, IStore.All, Index.cshtml
    }

    public IActionResult Pay(int id)
    {
        if (id == 0) return View("Index"); // => Index.cshtml
        return RedirectToAction("Index"); // => OrdersController.Index
    }

    public IActionResult Lines() => PartialView("_Line"); // => _Line.cshtml
}

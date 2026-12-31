package shop.orders;

import java.util.List;

public interface Repository<T> {
    T load(int id);

    List<T> everything();
}

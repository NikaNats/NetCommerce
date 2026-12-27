# Interactive diagrams

Open the `.html` files in a browser. Each one is drawn from the `.json` file with the same name.

The viewer code in the `.html` files was changed after archify wrote it: lookups keyed by node ids use `Map` and `Set`,
because CodeQL reports plain objects there (`js/remote-property-injection`). Drawing a file again brings the alerts back.

| Diagram | What it shows |
|---|---|
| [`netcommerce-architecture`](netcommerce-architecture.html) | The parts of the system and how they talk to each other |
| [`checkout-sequence`](checkout-sequence.html) | One purchase, from the button to the live order status |
| [`order-fulfillment-saga-lifecycle`](order-fulfillment-saga-lifecycle.html) | The states of an order's fulfilment and what moves it between them |

The diagrams that GitHub shows directly are in [Architecture Diagrams](../ARCHITECTURE_DIAGRAMS.md). When a diagram and
the code disagree, the code is right.

import { ApiError, apiFetch } from '@/lib/api/client.server';
import type { PaginatedResponse, Product, ProductListItem } from '@/lib/catalog/products';
import type { StockDto } from '@/lib/inventory/stock';
import type { OrderAddressInput, OrderDetails, OrderSummary } from '@/lib/orders/orders.server';

/**
 * Shop administration calls. Every endpoint requires the admin role on the server
 * (src/Api/Endpoints/Admin/AdminShopEndpoints.cs and the catalog/inventory writes).
 *
 * Nothing here is cached: staff must see their own change straight away.
 */

export interface AdminOrder {
  order: OrderDetails;
  customerName?: string | null;
  customerEmail?: string | null;
  shippingAddress: OrderAddressInput;
  notes?: string | null;
  paymentTransactionId?: string | null;
  refunds: PartialRefund[];
  /** Zero once the delivery fee was refunded. */
  refundableShipping: number;
}

/** `status` is the persisted enum OrderRefundStatus. */
export interface PartialRefund {
  id: string;
  amount: number;
  status: number;
  reason: string;
  failureReason?: string | null;
  createdAt: string;
}

export interface PartialRefundInput {
  /** New for every refund: the same id sent twice refunds once. */
  refundId: string;
  items: { productId: string; quantity: number }[];
  includeShipping: boolean;
  reason: string;
  restock: boolean;
}

/** Sales of the last twelve months, against the limit above which VAT registration is mandatory. */
export interface Turnover {
  amount: number;
  currency: string;
  vatRegistered: boolean;
  warningAmount: number;
  registrationAmount: number;
}

const read = <T>(path: string) => apiFetch<T>(path, { cache: 'no-store' });

const write = <T = void>(method: string, path: string, body?: unknown, contentType?: string) =>
  apiFetch<T>(path, { method, body, contentType, cache: 'no-store' });

async function readOrNull<T>(path: string): Promise<T | null> {
  try {
    return await read<T>(path);
  } catch (cause) {
    if (cause instanceof ApiError && cause.status === 404) return null;
    throw cause;
  }
}

function listQuery(params: Record<string, string | number | undefined>): string {
  const query = new URLSearchParams();
  for (const [name, value] of Object.entries(params)) {
    if (value !== undefined && value !== '') query.set(name, String(value));
  }
  return query.toString();
}

export interface OrderFilter {
  status?: number;
  search?: string;
  page: number;
}

export const listOrders = ({ status, search, page }: OrderFilter) =>
  read<PaginatedResponse<OrderSummary>>(`/api/admin/shop/orders?${listQuery({ status, search, page })}`);

export const getShopOrder = (id: string) => readOrNull<AdminOrder>(`/api/admin/shop/orders/${id}`);

export const shipOrder = (id: string, carrier: string, trackingNumber: string) =>
  write('POST', `/api/admin/shop/orders/${id}/ship`, { carrier, trackingNumber });

export const deliverOrder = (id: string) => write('POST', `/api/admin/shop/orders/${id}/deliver`);

export const cancelOrder = (id: string, reason: string) =>
  write('POST', `/api/admin/shop/orders/${id}/cancel`, { reason });

export const refundOrder = (id: string, reason: string, restock: boolean) =>
  write('POST', `/api/admin/shop/orders/${id}/refund`, { reason, restock });

export const refundOrderItems = (id: string, refund: PartialRefundInput) =>
  write('POST', `/api/admin/shop/orders/${id}/partial-refund`, refund);

export const listProducts = (search: string | undefined, page: number) =>
  read<PaginatedResponse<ProductListItem>>(`/api/admin/shop/products?${listQuery({ search, page })}`);

export const getShopProduct = (id: string) => readOrNull<Product>(`/api/admin/shop/products/${id}`);

export interface ProductInput {
  name: string;
  description: string;
  sku: string;
  weightKg?: number;
}

export const createProduct = (
  input: ProductInput & { price: number; currency: string; categoryId: string },
) => write<{ id: string }>('POST', '/api/v1/products', input);

export const updateProduct = (id: string, input: ProductInput) =>
  write('PUT', `/api/v1/products/${id}`, { productId: id, ...input });

export const updateProductPrice = (id: string, amount: number, currency: string) =>
  write('PATCH', `/api/v1/products/${id}/price`, { amount, currency }, 'application/merge-patch+json');

export const publishProduct = (id: string) => write('POST', `/api/v1/products/${id}/publish`);

export const archiveProduct = (id: string) => write('DELETE', `/api/v1/products/${id}`);

export async function addProductImage(id: string, file: File, displayOrder: number): Promise<void> {
  const form = new FormData();
  form.set('file', file);
  const { key } = await write<{ key: string }>('POST', '/api/v1/media/upload', form);
  await write('POST', `/api/v1/products/${id}/images`, {
    imageKey: key,
    displayOrder,
    isPrimary: displayOrder === 0,
  });
}

export const getStock = (productId: string) =>
  readOrNull<StockDto>(`/api/v1/inventory/product/${productId}`);

export const createStock = (productId: string, sku: string, initialQuantity: number) =>
  write('POST', '/api/v1/inventory', { productId, sku, initialQuantity });

export const changeStock = (stockId: string, quantityDelta: number, reason: string) =>
  write('PATCH', `/api/v1/inventory/${stockId}/quantity`, { quantityDelta, reason });

export const createCategory = (name: string, description: string) =>
  write('POST', '/api/v1/categories', { name, description, parentCategoryId: null, displayOrder: 0 });

export const getTurnover = () => read<Turnover>('/api/admin/shop/turnover');

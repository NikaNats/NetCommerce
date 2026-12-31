import { describe, expect, it } from 'vitest';

import { catalogHref, isIndexable, readFilters } from '@/lib/catalog/filters';
import { categoryPath, subcategories, topCategories, type Category } from '@/lib/catalog/categories';
import { pagesToShow } from '@/lib/navigation/pages';

describe('catalog filters', () => {
  it('survive the trip through the address', () => {
    const filters = readFilters({ q: ' desk ', min: '10,5', max: '90', sort: 'newest', view: 'list', page: '3' });
    expect(catalogHref({ slug: 'home' }, filters)).toBe('/catalog/home?q=desk&min=10.5&max=90&sort=newest&view=list&page=3');
  });

  it('ignore what is not a filter', () => {
    const filters = readFilters({ min: 'x', max: '-4', sort: 'drop table', view: 'x', page: '-1' });
    expect(filters).toEqual({ search: undefined, minPrice: undefined, maxPrice: undefined, sort: 'default', view: 'grid', page: 1 });
    expect(catalogHref(null, filters)).toBe('/catalog');
  });

  it('swap a price range that was typed the wrong way round', () => {
    expect(readFilters({ min: '90', max: '10' })).toMatchObject({ minPrice: 10, maxPrice: 90 });
  });

  it('let search engines index a category and its pages, not a filtered list', () => {
    expect(isIndexable(readFilters({ page: '2' }))).toBe(true);
    for (const params of [{ q: 'desk' }, { min: '1' }, { sort: 'newest' }, { view: 'list' }]) {
      expect(isIndexable(readFilters(params))).toBe(false);
    }
  });
});

describe('category tree', () => {
  const category = (id: string, parentCategoryId: string | null, isActive = true) =>
    ({ id, slug: id, name: id, description: '', displayOrder: 1, isActive, parentCategoryId }) satisfies Category;
  const all = [category('home', null), category('lamps', 'home'), category('desk', 'lamps'), category('old', 'home', false)];

  it('goes from the top category to the given one', () => {
    expect(categoryPath(all, 'desk').map(({ id }) => id)).toEqual(['home', 'lamps', 'desk']);
    expect(categoryPath(all, 'missing')).toEqual([]);
  });

  it('ends for data that points at itself', () => {
    expect(categoryPath([category('a', 'b'), category('b', 'a')], 'a')).toHaveLength(2);
  });

  it('leaves out inactive categories', () => {
    expect(topCategories(all).map(({ id }) => id)).toEqual(['home']);
    expect(subcategories(all, 'home').map(({ id }) => id)).toEqual(['lamps']);
  });
});

it('shows the pages around the current one', () => {
  expect(pagesToShow(1, 3)).toEqual([1, 2, 3]);
  expect(pagesToShow(5, 10)).toEqual([1, null, 4, 5, 6, null, 10]);
  expect(pagesToShow(4, 10)).toEqual([1, 2, 3, 4, 5, null, 10]);
});

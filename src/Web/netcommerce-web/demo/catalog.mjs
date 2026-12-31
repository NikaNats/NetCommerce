/**
 * A small invented catalog for looking at the storefront without the .NET API, and for the
 * browser tests. Nothing here reaches production: only demo/api.mjs and e2e/ import it.
 */
const id = (group, n) => `${group}0000000-0000-4000-8000-${String(n).padStart(12, '0')}`;

/** Photos of rooms with the products in them. Textiles has none, as a real shop may miss one. */
const SCENES = {
  home: 'scene-home.webp', kitchen: 'scene-kitchen.webp', workspace: 'scene-workspace.webp', audio: 'scene-audio.webp',
  accessories: 'scene-accessories.webp', furniture: 'scene-furniture.webp', lighting: 'scene-lighting.webp',
};

const category = (n, slug, name, description, parent = null) => ({
  id: id('c', n), slug, name, description, displayOrder: n, isActive: true,
  parentCategoryId: parent === null ? null : id('c', parent),
  imageFile: SCENES[slug] ?? null,
});

export const categories = [
  category(1, 'home', 'სახლი', 'ავეჯი და დეტალები, რომლებიც ყოველდღე გემსახურება.'),
  category(2, 'kitchen', 'სამზარეულო', 'ჭურჭელი და ნივთები სამზარეულოსთვის.'),
  category(3, 'workspace', 'სამუშაო სივრცე', 'ყველაფერი მშვიდი სამუშაო მაგიდისთვის.'),
  category(4, 'audio', 'აუდიო', 'ყურსასმენები და დინამიკები.'),
  category(5, 'accessories', 'აქსესუარები', 'ჩანთები, საათები და წვრილმანი ნივთები.'),
  category(6, 'furniture', 'ავეჯი', 'სკამები, მაგიდები, თაროები.', 1),
  category(7, 'lighting', 'განათება', 'მაგიდისა და იატაკის სანათები.', 1),
  category(8, 'textiles', 'ტექსტილი', 'ბალიშები და პლედები.', 1),
];

const MATERIALS = {
  chair: 'მუხა, ქაღალდის კანაფი', desk: 'კაკლის შპონი, ფოლადი', lamp: 'სელი, თიხა', mug: 'კერამიკა',
  bag: 'ბამბის ტილო', cushion: 'სელი', shelf: 'მუხა', vase: 'ქვის კერამიკა', kettle: 'უჟანგავი ფოლადი',
  blanket: 'მერინოსის მატყლი', floorlamp: 'ფოლადი', plate: 'კერამიკა',
};

const product = (n, slug, name, sku, price, categoryNumber, stock, photo, description, weight) => ({
  id: id('a', n), slug, name, sku, price, currency: 'GEL', categoryId: id('c', categoryNumber),
  stock, photo, description, status: 'Published',
  attributes: [
    ...(MATERIALS[photo] ? [{ key: 'material', displayName: 'მასალა', value: MATERIALS[photo] }] : []),
    { key: 'weight', displayName: 'წონა', value: `${String(weight).replace('.', ',')} კგ` },
  ],
});

export const products = [
  product(1, 'oak-chair', 'მუხის სკამი დაწნული საჯდომით', 'CHR-OAK-01', 420, 6, 14, 'chair', 'მსუბუქი სკამი მთლიანი მუხის ჩარჩოთი. საჯდომი ხელით არის დაწნული ქაღალდის კანაფით. კუთხეები მომრგვალებულია, ფეხებს კი რბილი ბალიშები აქვს, რომ იატაკი არ დაკაწროს.', 4.8),
  product(2, 'walnut-desk', 'კაკლის საწერი მაგიდა', 'DSK-WAL-02', 1290, 6, 3, 'desk', 'საწერი მაგიდა ორი უჯრითა და კაბელის არხით. ზედაპირი კაკლის შპონია, დაფარული მქრქალი ზეთით.', 28),
  product(3, 'table-lamp', 'მაგიდის სანათი ქსოვილის აბაჟურით', 'LMP-TBL-03', 185, 7, 22, 'lamp', 'თბილი, გაფანტული შუქი საღამოს კითხვისთვის. სელის აბაჟური და თიხის ძირი.', 1.9),
  product(4, 'ceramic-mug', 'კერამიკული ფინჯანი 300 მლ', 'MUG-CRM-04', 32, 2, 60, 'mug', 'ხელით ჩამოსხმული ფინჯანი მქრქალი ჭიქურით. შეიძლება ჭურჭლის სარეცხ მანქანაში გარეცხვა.', 0.4),
  product(5, 'wireless-headphones', 'უსადენო ყურსასმენი ხმაურის ჩახშობით', 'AUD-HDP-05', 549, 4, 9, 'headphones', 'უსადენო ყურსასმენი აქტიური ხმაურის ჩახშობით. ბატარეა 30 საათს ძლებს, რბილი ბალიშები კი ხანგრძლივი მოსმენისთვისაა.', 0.27),
  product(6, 'canvas-backpack', 'ტილოს ზურგჩანთა 18 ლ', 'BAG-CNV-06', 240, 5, 17, 'bag', 'სქელი ბამბის ტილო, რბილი განყოფილება 15 დიუმიანი ლეპტოპისთვის და ორი შიდა ჯიბე.', 0.9),
  product(7, 'wall-clock', 'კედლის საათი, თეთრი', 'CLK-WAL-07', 95, 5, 0, 'clock', 'უხმო მექანიზმი და დიდი, ადვილად წასაკითხი ციფერბლატი. დიამეტრი 30 სმ.', 0.8),
  product(8, 'linen-cushion', 'სელის ბალიში 50 × 50', 'TXT-CSH-08', 68, 8, 40, 'cushion', 'გარეცხილი სელის შალითა ფარული ელვით. შიგთავსი მოყვება.', 0.6),
  product(9, 'oak-shelf', 'მუხის კედლის თარო', 'SHF-OAK-09', 210, 6, 11, 'shelf', 'მინიმალისტური თარო ფარული სამაგრით. ტვირთამწეობა 12 კგ.', 3.2),
  product(10, 'low-profile-keyboard', 'დაბალი პროფილის კლავიატურა', 'KBD-LOW-10', 329, 3, 8, 'keyboard', 'მექანიკური კლავიატურა ჩუმი გადამრთველებით. უერთდება სამ მოწყობილობას ერთდროულად.', 0.7),
  product(11, 'wireless-mouse', 'უსადენო მაუსი', 'MSE-WRL-11', 119, 3, 25, 'mouse', 'ჩუმი ღილაკები და ზუსტი სენსორი. ერთი დამუხტვა დაახლოებით სამ თვეს ჰყოფნის.', 0.1),
  product(12, 'portable-speaker', 'პორტატული დინამიკი', 'AUD-SPK-12', 275, 4, 6, 'speaker', 'კომპაქტური დინამიკი ქსოვილის ზედაპირით. დაცულია წვიმისგან, უკრავს 12 საათს.', 0.55),
  product(13, 'stoneware-vase', 'ქვის კერამიკის ლარნაკი', 'VAS-STN-13', 88, 1, 19, 'vase', 'დაბალი ლარნაკი უხეში, ბუნებრივი ზედაპირით. სიმაღლე 22 სმ.', 1.1),
  product(15, 'dotted-notebook', 'წერტილოვანი რვეული A5', 'NTB-DOT-15', 24, 3, 120, 'notebook', '192 გვერდი, 100 გ/მ² ქაღალდი, რომელზეც მელანი არ გადის. იშლება სრულად, 180 გრადუსზე.', 0.35),
  product(16, 'wool-blanket', 'მატყლის პლედი', 'TXT-BLK-16', 310, 8, 7, 'blanket', 'რბილი მერინოსის მატყლი. ზომა 130 × 180 სმ.', 1.3),
  product(17, 'floor-lamp', 'იატაკის სანათი', 'LMP-FLR-17', 390, 7, 5, 'floorlamp', 'თხელი ფოლადის ღერო და მიმართული შუქი. სიმაღლე რეგულირდება 120-დან 160 სანტიმეტრამდე.', 5.4),
  product(18, 'dinner-plate', 'სადილის თეფში 26 სმ', 'PLT-DIN-18', 38, 2, 48, 'plate', 'მქრქალი ჭიქური, ოდნავ აწეული კიდე. კომპლექტში ერთი თეფშია.', 0.7),
  product(14, 'steel-kettle', 'ფოლადის ჩაიდანი', 'KET-STL-14', 160, 2, 13, 'kettle', 'უჟანგავი ფოლადის ჩაიდანი ვიწრო ყელით ზუსტი დასხმისთვის. მოცულობა 0,9 ლ.', 0.8),
];

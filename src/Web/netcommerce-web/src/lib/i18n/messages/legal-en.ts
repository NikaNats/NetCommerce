import type { LegalMessages } from '@/lib/i18n/messages/legal-ka';

export const legalEn: LegalMessages = {
  contact: 'Contact',
  identificationNumber: 'Identification number:',
  terms: {
    title: 'Terms of sale',
    sections: (shop) => [
      {
        heading: 'Seller',
        body: [`You buy from ${shop.legalName}, identification number ${shop.identificationNumber}. These terms apply to every order placed in this shop.`],
      },
      {
        heading: 'Prices and payment',
        body: [
          `${shop.vatRegistered ? 'The prices in the shop include VAT. ' : ''}The checkout shows the full price, including delivery, before you place the order. You pay by card. Stripe processes the payment and we never see your card number. The card is charged a few minutes after you place the order.`,
        ],
      },
      {
        heading: 'Changing your mind before delivery',
        body: [
          'You can cancel on the order page until the order is shipped. If the card has already been charged, we refund the full amount.',
        ],
      },
      {
        heading: 'Delivery',
        body: [
          `We deliver to: ${shop.deliveryCountries}. The order arrives at the address you enter within 30 calendar days at the latest. When it is shipped, its page shows the courier and the tracking number.`,
        ],
      },
      {
        heading: 'Returns',
        body: ['You may return goods within 14 calendar days.'],
        link: { href: '/legal/returns', text: 'Returns and refunds' },
      },
      {
        heading: 'Complaints',
        body: [
          `Write to ${shop.email}. If our answer does not satisfy you, you can turn to the Georgian Competition and Consumer Agency (gcca.gov.ge) or to a court.`,
        ],
      },
    ],
  },
  returns: {
    title: 'Returns and refunds',
    sections: (shop) => [
      {
        heading: '14 days to change your mind',
        body: [
          'You may withdraw from the purchase within 14 calendar days of receiving the goods, without giving a reason.',
        ],
      },
      {
        heading: 'How to return an order',
        steps: [
          `Write to ${shop.email} within the 14 days. You can fill in the form below or say the same in your own words.`,
          `Send the goods back to ${shop.address} within 7 calendar days of writing to us.`,
        ],
      },
      {
        heading: 'Your refund',
        body: [
          'We refund the full amount, including standard delivery, to the card you paid with, within 14 calendar days of your message. We may wait until the goods or proof of sending arrive. You pay for sending the goods back. If the goods lost value because you used them more than needed to check them, we may deduct that loss.',
        ],
      },
      {
        heading: 'What cannot be returned',
        body: [
          'Goods made to your order, goods that spoil quickly, and sealed goods that cannot be returned for hygiene or health reasons once opened.',
        ],
      },
      {
        heading: 'Withdrawal form',
        form: [
          `To: ${shop.legalName}, ${shop.address}, ${shop.email}`,
          'I withdraw from the purchase of the goods in this order. Order number:',
          'Date of the order:',
          'Date the goods were received:',
          'Name of the consumer:',
          'Address of the consumer:',
          'Signature (only on paper):',
          'Date:',
        ],
      },
      {
        heading: 'Faulty goods',
        body: [
          `If the goods are faulty or not what you ordered, write to ${shop.email}. The limits above do not apply.`,
        ],
      },
    ],
  },
  privacy: {
    title: 'Privacy',
    sections: (shop) => [
      {
        heading: 'What we keep',
        body: [
          'Your name, email, phone number, delivery address and orders. We use them to deliver your orders, answer you and meet accounting duties.',
        ],
      },
      {
        heading: 'How long we keep it',
        body: [
          `${shop.retentionYears} years after the end of the year in which the order is completed, because tax law obliges us to keep the documents. After that your name, email, phone number and street are erased from the order automatically. We keep your account until you ask us to delete it.`,
        ],
      },
      {
        heading: 'Who else receives it',
        body: [
          'The courier receives your name, address and phone number. Stripe processes the payment. Our email provider delivers order emails. We do not sell your data.',
        ],
      },
      {
        heading: 'Cookies',
        body: [
          'We set only the cookies that keep you signed in and remember the language you chose. Stripe sets its own on the checkout page to prevent fraud.',
        ],
      },
      {
        heading: 'Your rights',
        body: [
          `Write to ${shop.email} to see, correct or delete your data. We keep only what the law obliges us to keep, such as accounting records. You can complain to the Personal Data Protection Service.`,
        ],
      },
    ],
  },
};

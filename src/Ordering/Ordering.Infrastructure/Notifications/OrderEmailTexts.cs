using NetCommerce.Ordering.Domain.Orders;

namespace NetCommerce.Ordering.Infrastructure.Notifications;

/// <summary>
///     Wording of the order emails in one language. Every argument must already be
///     HTML-encoded, except in <see cref="ReceivedSubject"/> and <see cref="Subject"/>,
///     which are plain text.
/// </summary>
internal abstract record OrderEmailTexts(
    string Language,
    string DefaultName,
    string ReceivedTitle,
    string OrderNumberLabel,
    string TotalLabel,
    string ReasonLabel,
    string Questions,
    string Automated)
{
    public abstract ConfirmationTexts Confirmation { get; }

    public static OrderEmailTexts For(string? language) =>
        OrderLanguage.Normalize(language) == OrderLanguage.English ? new EnglishTexts() : new GeorgianTexts();

    public abstract string ReceivedSubject(string number);
    public abstract string ReceivedHeadline(string name);
    public abstract string ReceivedMessage(string number);
    public abstract string Greeting(string name);
    public abstract string Subject(OrderEmailKind kind, string number);
    public abstract string Headline(OrderEmailKind kind);
    public abstract string Message(OrderEmailKind kind, string number, string amount, string detail);

    // "Received", not "confirmed": the card is not charged yet, and the customer can still
    // cancel for a few minutes.
    private sealed record EnglishTexts() : OrderEmailTexts(
        OrderLanguage.English,
        DefaultName: "Customer",
        ReceivedTitle: "Order received",
        OrderNumberLabel: "Order number:",
        TotalLabel: "Total:",
        ReasonLabel: "Reason:",
        Questions: "If you have any questions, please contact our support team.",
        Automated: "This is an automated message from NetCommerce. Please do not reply.")
    {
        public override ConfirmationTexts Confirmation { get; } = new(
            Items: "Items",
            Delivery: "Delivery",
            Free: "Free",
            VatPart: "Including VAT",
            DeliveryAddress: "Delivery address:",
            Terms: "We deliver within 30 calendar days of the order at the latest. You can cancel on the order page until the order is shipped.",
            Payment: "You pay by card. The card is charged a few minutes after you place the order.",
            WithdrawalTitle: "14 days to change your mind",
            Withdrawal: "You may withdraw from the purchase within 14 calendar days of receiving the goods, without giving a reason. Send us the form below, or say the same in your own words, and send the goods back within 7 calendar days of that. We refund the full amount, including standard delivery, within 14 calendar days of your message. You pay for sending the goods back. Some goods cannot be returned, such as opened goods sealed for hygiene reasons: the shop's returns page lists them.",
            FormTitle: "Withdrawal form",
            FormTo: "To:",
            FormStatement: "I withdraw from the purchase of the goods in this order.",
            FormFields: ["Date of the order:", "Date the goods were received:", "Name of the consumer:", "Address of the consumer:", "Signature (only on paper):", "Date:"],
            SellerTitle: "Seller",
            IdentificationNumber: "Identification number:",
            ReturnsPage: "Returns and refunds",
            TermsPage: "Terms of sale");

        public override string ReceivedSubject(string number) => $"Order received - {number}";

        public override string ReceivedHeadline(string name) => $"Thank you for your order, {name}!";

        public override string ReceivedMessage(string number) =>
            $"We have received your order <strong>{number}</strong>. We will email you again once the payment has gone through.";

        public override string Greeting(string name) => $"Hello {name},";

        public override string Subject(OrderEmailKind kind, string number) => kind switch
        {
            OrderEmailKind.PaymentConfirmed => $"Payment received - order {number}",
            OrderEmailKind.Shipped => $"Your order {number} has shipped",
            OrderEmailKind.Delivered => $"Your order {number} was delivered",
            OrderEmailKind.Cancelled => $"Order {number} cancelled",
            OrderEmailKind.Refunded => $"Order {number} refunded",
            OrderEmailKind.PartiallyRefunded => $"Partial refund - order {number}",
            _ => $"Update on order {number}"
        };

        public override string Headline(OrderEmailKind kind) => kind switch
        {
            OrderEmailKind.PaymentConfirmed => "Payment received",
            OrderEmailKind.Shipped => "Your order is on its way",
            OrderEmailKind.Delivered => "Your order was delivered",
            OrderEmailKind.Cancelled => "Your order was cancelled",
            OrderEmailKind.Refunded => "Your order was refunded",
            OrderEmailKind.PartiallyRefunded => "Part of your money was refunded",
            _ => "Order update"
        };

        public override string Message(OrderEmailKind kind, string number, string amount, string detail) => kind switch
        {
            OrderEmailKind.PaymentConfirmed =>
                $"We have charged <strong>{amount}</strong> for order <strong>{number}</strong>. We are preparing it for shipping now.",
            OrderEmailKind.Shipped =>
                $"Order <strong>{number}</strong> has been handed to the courier."
                + (detail.Length > 0 ? $" Tracking number: <strong>{detail}</strong>." : string.Empty),
            OrderEmailKind.Delivered =>
                $"The courier reports that order <strong>{number}</strong> has been delivered.",
            OrderEmailKind.Cancelled =>
                $"Order <strong>{number}</strong> was cancelled. If you were charged, the money is returned to your card; banks usually show it within 5-10 business days.",
            OrderEmailKind.Refunded =>
                $"We have refunded order <strong>{number}</strong>. Banks usually show the refund within 5-10 business days.",
            OrderEmailKind.PartiallyRefunded =>
                $"We have refunded <strong>{detail}</strong> of order <strong>{number}</strong>. Banks usually show the refund within 5-10 business days.",
            _ => $"There is an update on order <strong>{number}</strong>."
        };
    }

    private sealed record GeorgianTexts() : OrderEmailTexts(
        OrderLanguage.Georgian,
        DefaultName: "მყიდველო",
        ReceivedTitle: "შეკვეთა მიღებულია",
        OrderNumberLabel: "შეკვეთის ნომერი:",
        TotalLabel: "სულ:",
        ReasonLabel: "მიზეზი:",
        Questions: "თუ კითხვები გაქვთ, დაუკავშირდით ჩვენს მხარდაჭერის გუნდს.",
        Automated: "ეს არის NetCommerce-ის ავტომატური წერილი. გთხოვთ, არ უპასუხოთ.")
    {
        public override ConfirmationTexts Confirmation { get; } = new(
            Items: "ნივთები",
            Delivery: "მიწოდება",
            Free: "უფასო",
            VatPart: "მათ შორის დღგ",
            DeliveryAddress: "მიწოდების მისამართი:",
            Terms: "შეკვეთას მოგიტანთ არაუგვიანეს 30 კალენდარული დღისა შეკვეთიდან. გაგზავნამდე შეკვეთის გაუქმება მისივე გვერდზე შეგიძლიათ.",
            Payment: "იხდით ბარათით. თანხა ბარათიდან შეკვეთის გაფორმებიდან რამდენიმე წუთში ჩამოიჭრება.",
            WithdrawalTitle: "14 დღე გადასაფიქრებლად",
            Withdrawal: "ნივთის მიღებიდან 14 კალენდარული დღის განმავლობაში შეგიძლიათ შენაძენზე უარი თქვათ მიზეზის დაუსახელებლად. გამოგვიგზავნეთ ქვემოთ მოცემული ფორმა, ან იგივე თქვენი სიტყვებით მოგვწერეთ, და ნივთი გამოგვიგზავნეთ წერილიდან 7 კალენდარულ დღეში. სრულ თანხას, სტანდარტული მიწოდების ფასის ჩათვლით, დაგიბრუნებთ თქვენი წერილიდან 14 კალენდარულ დღეში. ნივთის უკან გამოგზავნის ხარჯი თქვენია. ზოგი ნივთი არ ბრუნდება, მაგალითად, ჰიგიენის გამო დალუქული ნივთი, თუ გახსენით: სრული სია დაბრუნების გვერდზეა.",
            FormTitle: "უარის თქმის ფორმა",
            FormTo: "ვის:",
            FormStatement: "უარს ვამბობ ამ შეკვეთით შეძენილ ნივთებზე.",
            FormFields: ["შეკვეთის თარიღი:", "ნივთის მიღების თარიღი:", "მომხმარებლის სახელი:", "მომხმარებლის მისამართი:", "ხელმოწერა (მხოლოდ ქაღალდზე):", "თარიღი:"],
            SellerTitle: "გამყიდველი",
            IdentificationNumber: "საიდენტიფიკაციო კოდი:",
            ReturnsPage: "დაბრუნების წესი",
            TermsPage: "ყიდვის პირობები");

        public override string ReceivedSubject(string number) => $"შეკვეთა მიღებულია: {number}";

        public override string ReceivedHeadline(string name) => $"გმადლობთ შეკვეთისთვის, {name}!";

        public override string ReceivedMessage(string number) =>
            $"თქვენი შეკვეთა <strong>{number}</strong> მივიღეთ. როცა გადახდა დასრულდება, კიდევ ერთ წერილს გამოგიგზავნით.";

        public override string Greeting(string name) => $"გამარჯობა, {name}!";

        public override string Subject(OrderEmailKind kind, string number) => kind switch
        {
            OrderEmailKind.PaymentConfirmed => $"თანხა მიღებულია: შეკვეთა {number}",
            OrderEmailKind.Shipped => $"შეკვეთა {number} გზაშია",
            OrderEmailKind.Delivered => $"შეკვეთა {number} ჩაბარებულია",
            OrderEmailKind.Cancelled => $"შეკვეთა {number} გაუქმებულია",
            OrderEmailKind.Refunded => $"თანხა დაბრუნებულია: შეკვეთა {number}",
            OrderEmailKind.PartiallyRefunded => $"თანხის ნაწილი დაბრუნებულია: შეკვეთა {number}",
            _ => $"სიახლე შეკვეთაზე {number}"
        };

        public override string Headline(OrderEmailKind kind) => kind switch
        {
            OrderEmailKind.PaymentConfirmed => "თანხა მიღებულია",
            OrderEmailKind.Shipped => "თქვენი შეკვეთა გზაშია",
            OrderEmailKind.Delivered => "თქვენი შეკვეთა ჩაბარებულია",
            OrderEmailKind.Cancelled => "თქვენი შეკვეთა გაუქმებულია",
            OrderEmailKind.Refunded => "შეკვეთის თანხა დაბრუნებულია",
            OrderEmailKind.PartiallyRefunded => "თანხის ნაწილი დაბრუნებულია",
            _ => "სიახლე შეკვეთაზე"
        };

        public override string Message(OrderEmailKind kind, string number, string amount, string detail) => kind switch
        {
            OrderEmailKind.PaymentConfirmed =>
                $"შეკვეთისთვის <strong>{number}</strong> ბარათიდან ჩამოგეჭრათ <strong>{amount}</strong>. შეკვეთას უკვე ვამზადებთ გასაგზავნად.",
            OrderEmailKind.Shipped =>
                $"შეკვეთა <strong>{number}</strong> კურიერს გადავეცით."
                + (detail.Length > 0 ? $" გზავნილის ნომერი: <strong>{detail}</strong>." : string.Empty),
            OrderEmailKind.Delivered =>
                $"კურიერის ინფორმაციით, შეკვეთა <strong>{number}</strong> ჩაბარებულია.",
            OrderEmailKind.Cancelled =>
                $"შეკვეთა <strong>{number}</strong> გაუქმდა. თუ თანხა უკვე ჩამოგეჭრათ, ის ბარათზე დაგიბრუნდებათ. ბანკში ამას ჩვეულებრივ 5-10 სამუშაო დღე სჭირდება.",
            OrderEmailKind.Refunded =>
                $"შეკვეთის <strong>{number}</strong> თანხა დაგიბრუნეთ. ბანკში ამას ჩვეულებრივ 5-10 სამუშაო დღე სჭირდება.",
            OrderEmailKind.PartiallyRefunded =>
                $"შეკვეთიდან <strong>{number}</strong> დაგიბრუნეთ <strong>{detail}</strong>. ბანკში ამას ჩვეულებრივ 5-10 სამუშაო დღე სჭირდება.",
            _ => $"შეკვეთაზე <strong>{number}</strong> სიახლეა."
        };
    }
}

/// <summary>What the first email adds to the order itself: the terms the law wants in writing.</summary>
internal sealed record ConfirmationTexts(
    string Items,
    string Delivery,
    string Free,
    string VatPart,
    string DeliveryAddress,
    string Terms,
    string Payment,
    string WithdrawalTitle,
    string Withdrawal,
    string FormTitle,
    string FormTo,
    string FormStatement,
    IReadOnlyList<string> FormFields,
    string SellerTitle,
    string IdentificationNumber,
    string ReturnsPage,
    string TermsPage);

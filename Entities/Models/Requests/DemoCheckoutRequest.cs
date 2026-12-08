namespace Entities.Models.Requests;

public class DemoCheckoutRequest
{
    public Guid RequestId { get; set; }
    public List<DemoCheckoutItem> Items { get; set; } = [];
    public int BonusPointsUsed { get; set; }
}

public class DemoCheckoutItem
{
    public ulong ProductId { get; set; }
    public int Quantity { get; set; } = 1;
}

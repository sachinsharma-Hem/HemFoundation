namespace HemFoundation.Services.Inventory
{
    // Forms sent by the inventory pages (multipart/form-data or JSON).

    public class InvMasterDto
    {
        public string? Name { get; set; }
        public string? Kind { get; set; }
        public string? Contact { get; set; }
        public string? Phone { get; set; }
        public string? Email { get; set; }
        public string? Gstin { get; set; }
        public string? Address { get; set; }
        public bool? IsActive { get; set; }
        public bool? IsDefault { get; set; }
    }

    public class InvItemDto
    {
        public string? ItemCode { get; set; }
        public string? Name { get; set; }
        public int? CategoryId { get; set; }
        public string? Unit { get; set; }
        public string? Description { get; set; }
        public bool IsAsset { get; set; }
        public decimal? OpeningStock { get; set; }
        public decimal? OpeningRate { get; set; }
        public int? OpeningLocationId { get; set; }
        public decimal? MinStock { get; set; }
        public decimal? ReorderQty { get; set; }
        public bool? IsActive { get; set; }
        public bool RemoveImage { get; set; }
        public IFormFile? Image { get; set; }
    }

    public class InvAlertDto
    {
        public decimal? MinStock { get; set; }
        public decimal? ReorderQty { get; set; }
    }

    public class InvPurchaseDto
    {
        public int? ItemId { get; set; }
        public int? VendorId { get; set; }
        public decimal? Qty { get; set; }
        public decimal? UnitPrice { get; set; }
        public DateTime? PurchaseDate { get; set; }
        public string? BillNo { get; set; }
        public string? Remarks { get; set; }
        public bool ReceiveNow { get; set; }
        public int? LocationId { get; set; }
        public string? ReceivedBy { get; set; }
        public IFormFile? Bill { get; set; }
    }

    public class InvInwardDto
    {
        public int? PurchaseId { get; set; }
        public int? ItemId { get; set; }
        public int? VendorId { get; set; }
        public int? LocationId { get; set; }
        public decimal? Qty { get; set; }
        public decimal? UnitPrice { get; set; }
        public DateTime? InwardDate { get; set; }
        public string? ReceivedBy { get; set; }
        public string? ChallanNo { get; set; }
        public string? Remarks { get; set; }
    }

    public class InvIssueDto
    {
        public int? ItemId { get; set; }
        public int? LocationId { get; set; }
        public int? AssetId { get; set; }
        public decimal? Qty { get; set; }
        public string? IssuedTo { get; set; }
        public string? IssuedToPhone { get; set; }
        public string? Department { get; set; }
        public string? Purpose { get; set; }
        public DateTime? IssueDate { get; set; }
        public bool Returnable { get; set; } = true;
        public DateTime? ExpectedReturn { get; set; }
        public string? Condition { get; set; }
        public string? Remarks { get; set; }
        public IFormFile? Photo { get; set; }
    }

    public class InvReturnDto
    {
        public int? IssueId { get; set; }
        public decimal? QtyGood { get; set; }
        public decimal? QtyDamaged { get; set; }
        public decimal? QtyLost { get; set; }
        public DateTime? ReturnDate { get; set; }
        public string? ReceivedBy { get; set; }
        public string? Condition { get; set; }
        public string? Remarks { get; set; }
        public IFormFile? Photo { get; set; }
    }

    public class InvDamageDto
    {
        public int? ItemId { get; set; }
        public int? LocationId { get; set; }
        public string? Kind { get; set; }
        public decimal? Qty { get; set; }
        public DateTime? ReportDate { get; set; }
        public string? Remarks { get; set; }
        public IFormFile? Photo { get; set; }
    }

    public class InvAssetDto
    {
        public int? ItemId { get; set; }
        public string? AssetTag { get; set; }
        public string? SerialNo { get; set; }
        public string? Brand { get; set; }
        public string? Model { get; set; }
        public DateTime? PurchaseDate { get; set; }
        public decimal? PurchasePrice { get; set; }
        public DateTime? WarrantyTill { get; set; }
        public int? LocationId { get; set; }
        public bool AddToStock { get; set; }
        public string? Remarks { get; set; }
    }

    public class InvAssetStatusDto
    {
        public string? Status { get; set; }   // Damaged / Lost / Repaired
        public DateTime? Date { get; set; }
        public string? Remarks { get; set; }
    }

    public class InvTransferDto
    {
        public int? ItemId { get; set; }
        public int? FromLocationId { get; set; }
        public int? ToLocationId { get; set; }
        public decimal? Qty { get; set; }
        public DateTime? TransferDate { get; set; }
        public string? Remarks { get; set; }
    }

    public class InvAdjustDto
    {
        public int? ItemId { get; set; }
        public int? LocationId { get; set; }
        public decimal? PhysicalQty { get; set; }
        public string? Reason { get; set; }
        public DateTime? AdjustDate { get; set; }
    }

    public class InvListQuery
    {
        public string? Q { get; set; }
        public DateTime? From { get; set; }
        public DateTime? To { get; set; }
        public int? ItemId { get; set; }
        public int? CategoryId { get; set; }
        public int? LocationId { get; set; }
        public string? Status { get; set; }
        public int Page { get; set; } = 1;
        public int Size { get; set; } = 20;
    }
}

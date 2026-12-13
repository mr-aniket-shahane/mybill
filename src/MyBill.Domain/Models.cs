using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
namespace MyBill.Domain;
public abstract class TenantDocument { [BsonId] public string Id {get;set;}=ObjectId.GenerateNewId().ToString(); public string TenantId {get;set;}=""; public DateTime CreatedAtUtc {get;set;}=DateTime.UtcNow; public DateTime UpdatedAtUtc {get;set;}=DateTime.UtcNow; }
public sealed class Tenant { [BsonId] public string Id {get;set;}=ObjectId.GenerateNewId().ToString(); public string Code {get;set;}=""; public string Name {get;set;}=""; public string Status {get;set;}="Active"; public DateTime CreatedAtUtc {get;set;}=DateTime.UtcNow; }
public sealed class AppUser { [BsonId] public string Id {get;set;}=ObjectId.GenerateNewId().ToString(); public string Email {get;set;}=""; public string PasswordHash {get;set;}=""; public string DisplayName {get;set;}=""; public string Role {get;set;}="Viewer"; public string TenantId {get;set;}=""; public string PartyId {get;set;}=""; public string SecurityStamp {get;set;}=""; public bool IsActive {get;set;}=true; }
public sealed class Account : TenantDocument { public string Code {get;set;}=""; public string Name {get;set;}=""; public string Group {get;set;}="Assets"; public string Type {get;set;}="General"; public bool IsSystem {get;set;} }
public sealed class Party : TenantDocument { public string Name {get;set;}=""; public string Kind {get;set;}="Customer"; public string LedgerAccountId {get;set;}=""; public string Gstin {get;set;}=""; public string Phone {get;set;}=""; public string Email {get;set;}=""; public decimal CreditLimit {get;set;} public decimal OpeningBalance {get;set;} }
public sealed class Item : TenantDocument { public string Sku {get;set;}=""; public string Name {get;set;}=""; public string Brand {get;set;}=""; public string Category {get;set;}=""; public string HsnSac {get;set;}=""; public string Unit {get;set;}="Nos"; public decimal TaxRate {get;set;} public decimal OpeningStock {get;set;} public decimal UnitCost {get;set;} public decimal ReorderLevel {get;set;} }
public sealed class DocumentLine
{
    public string ItemId { get; set; } = "";
    public string Description { get; set; } = "";
    public decimal Quantity { get; set; }
    public decimal Rate { get; set; }
    public decimal DiscountPercent { get; set; }
    public decimal TaxRate { get; set; }
    public decimal Amount
    {
        get
        {
            var gross = decimal.Round(Quantity * Rate, 2, MidpointRounding.AwayFromZero);
            var discount = decimal.Round(gross * DiscountPercent / 100m, 2, MidpointRounding.AwayFromZero);
            return decimal.Round(gross - discount, 2, MidpointRounding.AwayFromZero);
        }
    }
    public decimal TaxAmount => decimal.Round(Amount * TaxRate / 100m, 2, MidpointRounding.AwayFromZero);
}
public sealed class BusinessDocument : TenantDocument
{
    public string Number { get; set; } = "";
    public string Kind { get; set; } = "SalesInvoice";
    public string Status { get; set; } = "Draft";
    public string PartyId { get; set; } = "";
    public DateTime DocumentDate { get; set; } = DateTime.UtcNow.Date;
    public DateTime? DueDate { get; set; }
    public List<DocumentLine> Lines { get; set; } = [];
    public decimal DiscountTotal { get; set; }
    public decimal RoundOff { get; set; }
    public decimal PaidAmount { get; set; }
    public decimal Subtotal => Lines.Sum(x => x.Amount);
    public decimal TaxTotal => Lines.Sum(x => x.TaxAmount);
    public decimal Total => Subtotal - DiscountTotal + TaxTotal + RoundOff;
    public decimal Outstanding => Math.Max(0m, Total - PaidAmount);
    public string? ConvertedFromId { get; set; }
    public string? PostingKey { get; set; }
    public DateTime? PostedAtUtc { get; set; }
}
public sealed class StockEntry : TenantDocument { public string ItemId {get;set;}=""; public string MovementType {get;set;}="Adjustment"; public decimal QuantityDelta {get;set;} public decimal UnitCost {get;set;} public string ReferenceDocumentId {get;set;}=""; public string ReferenceNumber {get;set;}=""; }
public sealed class JournalEntry : TenantDocument { public string VoucherNumber {get;set;}=""; public string SourceDocumentId {get;set;}=""; public DateTime EntryDate {get;set;}=DateTime.UtcNow.Date; public List<JournalLine> Lines {get;set;}=[]; public decimal Debits=>Lines.Sum(x=>x.Debit); public decimal Credits=>Lines.Sum(x=>x.Credit); }
public sealed class JournalLine { public string AccountId {get;set;}=""; public string AccountName {get;set;}=""; public decimal Debit {get;set;} public decimal Credit {get;set;} public string Narration {get;set;}=""; }
public sealed class AuditEntry : TenantDocument { public string Actor {get;set;}=""; public string Action {get;set;}=""; public string EntityType {get;set;}=""; public string EntityId {get;set;}=""; public string Detail {get;set;}=""; }
public sealed class NumberSequence : TenantDocument { public string Prefix {get;set;}=""; public long Value {get;set;} }
public static class Roles { public const string GlobalAdmin="GlobalAdmin", TenantAdmin="TenantAdmin", Accountant="Accountant", SalesBilling="SalesBilling", StoreInventory="StoreInventory", Viewer="Viewer", Party="Party"; public static readonly string[] Staff=[GlobalAdmin,TenantAdmin,Accountant,SalesBilling,StoreInventory,Viewer]; public static readonly string[] All=[..Staff,Party]; }

namespace CSweet.UI.Components.Finance;

// Public landing pages only. Check program scope, tax year and cost on the linked
// authority page. A directory entry is not an eligibility or availability decision.
internal static class FilingSites
{
    // State names also identify the corresponding entries in the IRS state directory.
    public static readonly IReadOnlyDictionary<string, string> Names = new Dictionary<string, string>
    {
        ["AL"] = "Alabama",
        ["AK"] = "Alaska",
        ["AZ"] = "Arizona",
        ["AR"] = "Arkansas",
        ["CA"] = "California",
        ["CO"] = "Colorado",
        ["CT"] = "Connecticut",
        ["DE"] = "Delaware",
        ["DC"] = "District of Columbia",
        ["FL"] = "Florida",
        ["GA"] = "Georgia",
        ["HI"] = "Hawaii",
        ["ID"] = "Idaho",
        ["IL"] = "Illinois",
        ["IN"] = "Indiana",
        ["IA"] = "Iowa",
        ["KS"] = "Kansas",
        ["KY"] = "Kentucky",
        ["LA"] = "Louisiana",
        ["ME"] = "Maine",
        ["MD"] = "Maryland",
        ["MA"] = "Massachusetts",
        ["MI"] = "Michigan",
        ["MN"] = "Minnesota",
        ["MS"] = "Mississippi",
        ["MO"] = "Missouri",
        ["MT"] = "Montana",
        ["NE"] = "Nebraska",
        ["NV"] = "Nevada",
        ["NH"] = "New Hampshire",
        ["NJ"] = "New Jersey",
        ["NM"] = "New Mexico",
        ["NY"] = "New York",
        ["NC"] = "North Carolina",
        ["ND"] = "North Dakota",
        ["OH"] = "Ohio",
        ["OK"] = "Oklahoma",
        ["OR"] = "Oregon",
        ["PA"] = "Pennsylvania",
        ["RI"] = "Rhode Island",
        ["SC"] = "South Carolina",
        ["SD"] = "South Dakota",
        ["TN"] = "Tennessee",
        ["TX"] = "Texas",
        ["UT"] = "Utah",
        ["VT"] = "Vermont",
        ["VA"] = "Virginia",
        ["WA"] = "Washington",
        ["WV"] = "West Virginia",
        ["WI"] = "Wisconsin",
        ["WY"] = "Wyoming",
        ["US"] = "Federal",
        ["AS"] = "American Samoa",
        ["GU"] = "Guam",
        ["MP"] = "Northern Mariana Islands",
        ["PR"] = "Puerto Rico",
        ["VI"] = "U.S. Virgin Islands"
    };
    public const string Business = "https://www.irs.gov/e-file-providers/e-file-for-business-and-self-employed-taxpayers";
    public const string Fillable = "https://www.irs.gov/e-file-providers/free-file-fillable-forms";
    public const string Guided = "https://www.irs.gov/e-file-do-your-taxes-for-free";
    public const string Volunteer = "https://www.irs.gov/individuals/irs-free-tax-return-preparation-programs";

    // Reviewed 2026-12-12. Links describe individual programs, never entity returns.
    public static (string Name, string Url)? Individual(string code) => code switch
    {
        "AL" => ("My Alabama Taxes", "https://www.revenue.alabama.gov/individual-corporate/individual-income-tax-electronic-filing-options/"),
        "CA" => ("CalFile", "https://www.ftb.ca.gov/file/ways-to-file/online/calfile/"),
        "CO" => ("Revenue Online", "https://tax.colorado.gov/training/file-individual-income-tax-online"),
        "CT" => ("myconneCT", "https://portal.ct.gov/drs/individuals/forms-and-instructions-assistance"),
        "DC" => ("MyTax.DC.gov", "https://otr.cfo.dc.gov/page/individual-income-tax-forms"),
        "DE" => ("Delaware Taxpayer Portal", "https://revenue.delaware.gov/personal-income-tax-forms/"),
        "HI" => ("Hawaii Tax Online", "https://tax.hawaii.gov/eSERVICES/"),
        "IL" => ("MyTax Illinois", "https://tax.illinois.gov/programs/mytax/il-1040.html"),
        "KS" => ("Kansas WebFile", "https://www.ksrevenue.gov/iiwebfile.html"),
        "KY" => ("KY File", "https://revenue.ky.gov/Individual/Pages/Free-Electronic-Filing.aspx"),
        "LA" => ("LaTAP", "https://revenue.louisiana.gov/EServices/LouisianaFileOnlineLinks"),
        "MA" => ("MassTaxConnect", "https://www.mass.gov/info-details/general-information-about-using-masstaxconnect"),
        "MD" => ("Maryland Tax Connect", "https://www.marylandcomptroller.gov/individuals/tax-services/mtc-individual-taxpayers.html"),
        "ME" => ("Maine Tax Portal", "https://www11.maine.gov/revenue/electronic-services/maine-electronic-filing"),
        "MI" => ("Michigan Treasury", "https://www.michigan.gov/taxes/mitreasuryeservices/portals/citizen/access-levels"),
        "NJ" => ("NJ Online Filing", "https://www.nj.gov/treasury/revenue/elf1i.shtml"),
        "NM" => ("Taxpayer Access Point", "https://www.tax.newmexico.gov/individuals/personal-income-tax-information-overview/refunds/"),
        "OH" => ("Ohio eServices", "https://tax.ohio.gov/individual/file-now-landing"),
        "OK" => ("OkTAP", "https://oklahoma.gov/tax/individuals/file-taxes.html"),
        "OR" => ("Direct File Oregon", "https://www.oregon.gov/dor/programs/individuals/pages/direct_file_or.aspx"),
        "PA" => ("myPATH", "https://www.pa.gov/services/revenue/file-a-pennsylvania-income-tax-return"),
        "UT" => ("Taxpayer Access Point", "https://tax.utah.gov/online-services/income-tax/"),
        "WI" => ("WisTax", "https://www.revenue.wi.gov/Pages/FAQS/ise-WisTax.aspx"),
        _ => null
    };

    public static string Authority(string area) => area switch
    {
        "AS" => "https://www.americansamoa.gov/tax-office",
        "GU" => "https://www.guamtax.com/forms/index.html",
        "MP" => "https://www.finance.gov.mp/forms.php",
        "PR" => "https://hacienda.pr.gov/",
        "VI" => "https://bir.vi.gov/",
        "US" => "https://www.irs.gov/filing/individuals/how-to-file",
        _ => "https://www.irs.gov/businesses/small-businesses-self-employed/" +
            Names[area].ToLowerInvariant().Replace(' ', '-')
    };
}

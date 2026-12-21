using System.Globalization;

namespace SmoothBudget.Core.Flights;

/// <param name="State">The state or province ("CO", "AB"); <paramref name="Zone"/> its IANA time zone; <paramref name="Place"/> the town
/// it's in, for the flight page ("Denver, CO").</param>
public sealed record Airport(string Code, double Lat, double Lon, string City, string? State = null, string? Zone = null, string? Place = null)
{
    /// <summary>"Denver, CO", or the city alone when the state isn't known.</summary>
    public string Location => State is null ? Place ?? City : $"{Place ?? City}, {State}";
}

/// <summary>
/// Where airports are, for the Flights maps and the miles in Stats (plan 5.4, DECISIONS.md 392): the US and Canadian
/// airports a regional schedule is likely to touch, from public airport data, to about a hundredth of a degree. An airport
/// that isn't here still shows everywhere by its code; it's only left off the maps and the miles.
/// </summary>
public static class Airports
{
    private const string Data = """
        ABI 32.4113 -99.6819 Abilene|ABQ 35.0402 -106.6092 Albuquerque|ABR 45.4491 -98.4218 Aberdeen|ACT 31.6113 -97.2305 Waco
        ALB 42.7483 -73.8017 Albany|ALS 37.4349 -105.8667 Alamosa|AMA 35.2194 -101.7059 Amarillo|ANC 61.1743 -149.9963 Anchorage
        ASE 39.2232 -106.8688 Aspen|ATL 33.6407 -84.4277 Atlanta|ATW 44.2581 -88.5191 Appleton|AUS 30.1945 -97.6699 Austin
        BDL 41.9389 -72.6832 Hartford|BFF 41.8740 -103.5956 Scottsbluff|BHM 33.5629 -86.7535 Birmingham|BIL 45.8077 -108.5429 Billings
        BIS 46.7727 -100.7458 Bismarck|BMI 40.4771 -88.9159 Bloomington|BNA 36.1263 -86.6774 Nashville|BOI 43.5644 -116.2228 Boise
        BOS 42.3656 -71.0096 Boston|BRO 25.9068 -97.4259 Brownsville|BTM 45.9548 -112.4975 Butte|BTR 30.5332 -91.1496 Baton Rouge
        BUF 42.9405 -78.7322 Buffalo|BUR 34.2007 -118.3590 Burbank|BWI 39.1754 -76.6684 Baltimore|BZN 45.7775 -111.1530 Bozeman
        CDC 37.7010 -113.0988 Cedar City|CHA 35.0353 -85.2038 Chattanooga|CHS 32.8986 -80.0405 Charleston|CID 41.8847 -91.7108 Cedar Rapids
        CLE 41.4058 -81.8539 Cleveland|CLL 30.5886 -96.3638 College Station|CLT 35.2144 -80.9473 Charlotte|CMH 39.9980 -82.8919 Columbus
        CMI 40.0392 -88.2781 Champaign|CNY 38.7550 -109.7548 Moab|COD 44.5202 -109.0238 Cody|COS 38.8058 -104.7008 Colorado Springs
        COU 38.8181 -92.2196 Columbia|CPR 42.9080 -106.4644 Casper|CRP 27.7704 -97.5012 Corpus Christi|CVG 39.0488 -84.6678 Cincinnati
        CEZ 37.3030 -108.6281 Cortez|CYS 41.1557 -104.8118 Cheyenne|DAL 32.8471 -96.8518 Dallas Love Field|DCA 38.8512 -77.0402 Washington National
        DDC 37.7634 -99.9656 Dodge City|DEN 39.8617 -104.6731 Denver|DFW 32.8998 -97.0403 Dallas/Fort Worth|DIK 46.7974 -102.8019 Dickinson
        DLH 46.8421 -92.1936 Duluth|DRO 37.1515 -107.7538 Durango|DSM 41.5340 -93.6631 Des Moines|DTW 42.2162 -83.3554 Detroit
        EAR 40.7270 -99.0068 Kearney|EGE 39.6426 -106.9177 Vail|ELP 31.8072 -106.3778 El Paso|EUG 44.1246 -123.2119 Eugene
        EVV 38.0370 -87.5324 Evansville|EWR 40.6895 -74.1745 Newark|FAR 46.9207 -96.8158 Fargo|FAT 36.7762 -119.7181 Fresno
        FCA 48.3105 -114.2560 Kalispell|FLG 35.1385 -111.6712 Flagstaff|FLL 26.0742 -80.1506 Fort Lauderdale|FMN 36.7412 -108.2299 Farmington
        FSD 43.5820 -96.7419 Sioux Falls|FSM 35.3366 -94.3674 Fort Smith|GCC 44.3489 -105.5394 Gillette|GCK 37.9275 -100.7244 Garden City
        GEG 47.6199 -117.5338 Spokane|GFK 47.9493 -97.1761 Grand Forks|GJT 39.1224 -108.5267 Grand Junction|GRB 44.4851 -88.1296 Green Bay
        GRI 40.9675 -98.3096 Grand Island|GRR 42.8808 -85.5228 Grand Rapids|GTF 47.4820 -111.3707 Great Falls|GUC 38.5339 -106.9331 Gunnison
        HDN 40.4812 -107.2177 Steamboat Springs|HLN 46.6068 -111.9827 Helena|HNL 21.3187 -157.9225 Honolulu|HOB 32.6875 -103.2170 Hobbs
        HOU 29.6454 -95.2789 Houston Hobby|HRL 26.2285 -97.6544 Harlingen|HSV 34.6372 -86.7751 Huntsville|HYS 38.8422 -99.2732 Hays
        IAD 38.9531 -77.4565 Washington Dulles|IAH 29.9902 -95.3368 Houston|ICT 37.6499 -97.4331 Wichita|IDA 43.5146 -112.0708 Idaho Falls
        IND 39.7173 -86.2944 Indianapolis|JAC 43.6073 -110.7377 Jackson Hole|JAN 32.3112 -90.0759 Jackson|JAX 30.4941 -81.6879 Jacksonville
        JFK 40.6413 -73.7781 New York JFK|JLN 37.1518 -94.4983 Joplin|LAR 41.3121 -105.6750 Laramie|LAS 36.0840 -115.1537 Las Vegas
        LAW 34.5677 -98.4166 Lawton|LAX 33.9416 -118.4085 Los Angeles|LBB 33.6636 -101.8228 Lubbock|LBF 41.1262 -100.6837 North Platte
        LFT 30.2053 -91.9876 Lafayette|LGA 40.7769 -73.8740 New York LaGuardia|LIT 34.7294 -92.2243 Little Rock|LNK 40.8510 -96.7592 Lincoln
        LRD 27.5438 -99.4616 Laredo|LWS 46.3745 -117.0154 Lewiston|MAF 31.9425 -102.2019 Midland|MCI 39.2976 -94.7139 Kansas City
        MCO 28.4312 -81.3081 Orlando|MDW 41.7868 -87.7522 Chicago Midway|MEM 35.0424 -89.9767 Memphis|MFE 26.1758 -98.2386 McAllen
        MFR 42.3742 -122.8735 Medford|MIA 25.7959 -80.2870 Miami|MKE 42.9472 -87.8966 Milwaukee|MLI 41.4485 -90.5075 Moline
        MOT 48.2594 -101.2803 Minot|MRY 36.5870 -121.8430 Monterey|MSN 43.1399 -89.3375 Madison|MSO 46.9163 -114.0906 Missoula
        MSP 44.8848 -93.2223 Minneapolis|MSY 29.9934 -90.2580 New Orleans|MTJ 38.5098 -107.8938 Montrose|OAK 37.7126 -122.2197 Oakland
        OKC 35.3931 -97.6007 Oklahoma City|OMA 41.3032 -95.8941 Omaha|ONT 34.0560 -117.6012 Ontario|ORD 41.9742 -87.9073 Chicago O’Hare
        PDX 45.5898 -122.5951 Portland|PHL 39.8744 -75.2424 Philadelphia|PHX 33.4342 -112.0116 Phoenix|PIA 40.6642 -89.6933 Peoria
        PIH 42.9098 -112.5960 Pocatello|PIR 44.3827 -100.2860 Pierre|PIT 40.4915 -80.2329 Pittsburgh|PRC 34.6545 -112.4196 Prescott
        PSC 46.2647 -119.1190 Pasco|PSP 33.8297 -116.5067 Palm Springs|PUB 38.2891 -104.4966 Pueblo|PVD 41.7267 -71.4204 Providence
        RAP 44.0453 -103.0574 Rapid City|RDM 44.2541 -121.1500 Redmond|RDU 35.8801 -78.7880 Raleigh-Durham|RIW 43.0642 -108.4598 Riverton
        RKS 41.5942 -109.0652 Rock Springs|RNO 39.4991 -119.7681 Reno|ROC 43.1189 -77.6724 Rochester|ROW 33.3016 -104.5306 Roswell
        RST 43.9083 -92.5000 Rochester|SAF 35.6171 -106.0894 Santa Fe|SAN 32.7338 -117.1933 San Diego|SAT 29.5337 -98.4698 San Antonio
        SAV 32.1276 -81.2021 Savannah|SBA 34.4262 -119.8404 Santa Barbara|SBP 35.2368 -120.6424 San Luis Obispo|SDF 38.1744 -85.7360 Louisville
        SEA 47.4502 -122.3088 Seattle|SFO 37.6213 -122.3790 San Francisco|SGF 37.2457 -93.3886 Springfield|SGU 37.0364 -113.5103 St. George
        SHR 44.7692 -106.9803 Sheridan|SHV 32.4466 -93.8256 Shreveport|SJC 37.3626 -121.9290 San Jose|SJT 31.3577 -100.4963 San Angelo
        SLC 40.7899 -111.9791 Salt Lake City|SLN 38.7910 -97.6522 Salina|SMF 38.6954 -121.5908 Sacramento|SNA 33.6757 -117.8682 Santa Ana
        SPI 39.8441 -89.6779 Springfield|STL 38.7487 -90.3700 St. Louis|SUN 43.5044 -114.2962 Sun Valley|SUX 42.4026 -96.3844 Sioux City
        SYR 43.1112 -76.1063 Syracuse|TPA 27.9755 -82.5332 Tampa|TUL 36.1984 -95.8881 Tulsa|TUS 32.1161 -110.9410 Tucson
        TWF 42.4818 -114.4877 Twin Falls|TYR 32.3541 -95.4024 Tyler|TYS 35.8110 -83.9940 Knoxville|VEL 40.4409 -109.5099 Vernal
        XNA 36.2819 -94.3068 Northwest Arkansas|XWA 48.2580 -103.7487 Williston|YEG 53.3097 -113.5800 Edmonton|YQR 50.4319 -104.6658 Regina
        YUL 45.4706 -73.7408 Montreal|YUM 32.6566 -114.6060 Yuma|YVR 49.1947 -123.1792 Vancouver|YWG 49.9100 -97.2399 Winnipeg
        YXE 52.1708 -106.6997 Saskatoon|YYC 51.1315 -114.0106 Calgary|YYZ 43.6777 -79.6248 Toronto
        ACV 40.9781 -124.1086 Arcata|ALO 42.5571 -92.4003 Waterloo|ALW 46.0949 -118.2880 Walla Walla|ATY 44.9140 -97.1547 Watertown
        BJI 47.5094 -94.9337 Bemidji|BLI 48.7928 -122.5375 Bellingham|BRD 46.3983 -94.1381 Brainerd|CEC 41.7802 -124.2366 Crescent City
        CIC 39.7954 -121.8584 Chico|CWA 44.7776 -89.6668 Wausau|DBQ 42.4020 -90.7095 Dubuque|DVL 48.1142 -98.9088 Devils Lake
        EAT 47.3989 -120.2069 Wenatchee|EAU 44.8658 -91.4843 Eau Claire|EKO 40.8249 -115.7917 Elko|GCN 35.9524 -112.1470 Grand Canyon
        HIB 47.3866 -92.8390 Hibbing|HON 44.3852 -98.2285 Huron|INL 48.5662 -93.4031 International Falls|IPL 32.8342 -115.5787 Imperial
        JMS 46.9297 -98.6782 Jamestown|MCE 37.2847 -120.5139 Merced|MCK 40.2063 -100.5921 McCook|MOD 37.6258 -120.9544 Modesto
        OTH 43.4171 -124.2460 North Bend|PAE 47.9063 -122.2816 Everett|PGA 36.9261 -111.4483 Page|PUW 46.7439 -117.1096 Pullman
        RDD 40.5090 -122.2934 Redding|RHI 45.6312 -89.4675 Rhinelander|SCK 37.8942 -121.2386 Stockton|STS 38.5090 -122.8129 Santa Rosa
        TVF 48.0657 -96.1850 Thief River Falls|YKM 46.5682 -120.5440 Yakima
        """;

/// <summary>
    /// Each airport's state or province, its time zone (E, C, M, P, Z for Arizona, A, H, R for Saskatchewan) and, where the
    /// name above is the airport's, the place it's in (L13: "Denver, CO" on the flight page).
    /// </summary>
    private const string Where = """
        ABI TX C|ABQ NM M|ABR SD C|ACT TX C|ACV CA P|ALB NY E
        ALO IA C|ALS CO M|ALW WA P|AMA TX C|ANC AK A|ASE CO M
        ATL GA E|ATW WI C|ATY SD C|AUS TX C|BDL CT E|BFF NE M
        BHM AL C|BIL MT M|BIS ND C|BJI MN C|BLI WA P|BMI IL C Bloomington
        BNA TN C|BOI ID M|BOS MA E|BRD MN C|BRO TX C|BTM MT M
        BTR LA C|BUF NY E|BUR CA P|BWI MD E|BZN MT M|CDC UT M
        CEC CA P|CEZ CO M|CHA TN E|CHS SC E|CIC CA P|CID IA C
        CLE OH E|CLL TX C College Station|CLT NC E|CMH OH E|CMI IL C Champaign|CNY UT M Moab
        COD WY M|COS CO M|COU MO C|CPR WY M|CRP TX C|CVG KY E
        CWA WI C|CYS WY M|DAL TX C Dallas|DBQ IA C|DCA VA E Washington|DDC KS C
        DEN CO M|DFW TX C Dallas|DIK ND M|DLH MN C|DRO CO M|DSM IA C
        DTW MI E|DVL ND C|EAR NE C|EAT WA P|EAU WI C|EGE CO M Eagle
        EKO NV P|ELP TX M|EUG OR P|EVV IN C|EWR NJ E|FAR ND C
        FAT CA P|FCA MT M|FLG AZ Z|FLL FL E|FMN NM M|FSD SD C
        FSM AR C|GCC WY M|GCK KS C|GCN AZ Z Grand Canyon|GEG WA P|GFK ND C
        GJT CO M|GRB WI C|GRI NE C|GRR MI E|GTF MT M|GUC CO M
        HDN CO M Hayden|HIB MN C|HLN MT M|HNL HI H|HOB NM M|HON SD C
        HOU TX C Houston|HRL TX C|HSV AL C|HYS KS C|IAD VA E Washington|IAH TX C Houston
        ICT KS C|IDA ID M|IND IN E|INL MN C|IPL CA P Imperial|JAC WY M Jackson
        JAN MS C|JAX FL E|JFK NY E New York|JLN MO C|JMS ND C|LAR WY M
        LAS NV P|LAW OK C|LAX CA P|LBB TX C|LBF NE C|LFT LA C
        LGA NY E New York|LIT AR C|LNK NE C|LRD TX C|LWS ID P|MAF TX C
        MCE CA P|MCI MO C|MCK NE C|MCO FL E|MDW IL C Chicago|MEM TN C
        MFE TX C|MFR OR P|MIA FL E|MKE WI C|MLI IL C Moline|MOD CA P
        MOT ND C|MRY CA P|MSN WI C|MSO MT M|MSP MN C|MSY LA C
        MTJ CO M|OAK CA P|OKC OK C|OMA NE C|ONT CA P|ORD IL C Chicago
        OTH OR P North Bend|PAE WA P Everett|PDX OR P|PGA AZ Z|PHL PA E|PHX AZ Z
        PIA IL C|PIH ID M|PIR SD C|PIT PA E|PRC AZ Z|PSC WA P
        PSP CA P|PUB CO M|PUW WA P|PVD RI E|RAP SD M|RDD CA P
        RDM OR P|RDU NC E|RHI WI C|RIW WY M|RKS WY M|RNO NV P
        ROC NY E|ROW NM M|RST MN C|SAF NM M|SAN CA P|SAT TX C
        SAV GA E|SBA CA P|SBP CA P|SCK CA P|SDF KY E|SEA WA P
        SFO CA P|SGF MO C|SGU UT M|SHR WY M|SHV LA C|SJC CA P
        SJT TX C|SLC UT M|SLN KS C|SMF CA P|SNA CA P Santa Ana|SPI IL C
        STL MO C|STS CA P|SUN ID M Hailey|SUX IA C|SYR NY E|TPA FL E
        TUL OK C|TUS AZ Z|TVF MN C|TWF ID M|TYR TX C|TYS TN E
        VEL UT M|XNA AR C Bentonville|XWA ND C|YEG AB M|YKM WA P|YQR SK R
        YUL QC E|YUM AZ Z|YVR BC P|YWG MB C|YXE SK R|YYC AB M
        YYZ ON E
        """;

    private static readonly Dictionary<char, string> Zones = new()
    {
        ['E'] = "America/New_York", ['C'] = "America/Chicago", ['M'] = "America/Denver", ['Z'] = "America/Phoenix", ['P'] = "America/Los_Angeles",
        ['A'] = "America/Anchorage", ['H'] = "Pacific/Honolulu", ['R'] = "America/Regina",
    };

    private static readonly Dictionary<string, (string State, string Zone, string? Place)> Places = Where
        .Split(['|', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(e => e.Split(' ', 4))
        .ToDictionary(p => p[0], p => (p[1], Zones[p[2][0]], p.Length > 3 ? p[3] : null), StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, Airport> Table = Data
        .Split(['|', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(e => e.Split(' ', 4))
        .Select(p => (p, w: Places.GetValueOrDefault(p[0])))
        .Select(x => new Airport(x.p[0], double.Parse(x.p[1], CultureInfo.InvariantCulture), double.Parse(x.p[2], CultureInfo.InvariantCulture), x.p[3],
            x.w.State, x.w.Zone, x.w.Place))
        .ToDictionary(a => a.Code, StringComparer.OrdinalIgnoreCase);

    public static Airport? Find(string code) => Table.GetValueOrDefault(code.Trim());

    /// <summary>
    /// The four-letter code weather reports use (L8): K before a lower-48 code, C before a Canadian Y code, P for Alaska and
    /// Hawaii (PANC, PHNL and the like).
    /// </summary>
    public static string Icao(string code)
    {
        var c = code.Trim().ToUpperInvariant();
        if (c.Length == 4) return c;
        return c switch
        {
            "ANC" or "FAI" or "JNU" or "KTN" or "SIT" or "BET" or "ADQ" or "OME" or "OTZ" or "BRW" or "CDV" or "YAK" or "DLG" or "AKN" => "P" + c,
            "HNL" or "OGG" or "KOA" or "LIH" or "ITO" => "P" + c,
            _ when c.StartsWith('Y') => "C" + c,
            _ => "K" + c,
        };
    }

    /// <summary>Great-circle statute miles between two airports, or null when either isn't known.</summary>
    public static int? Miles(string from, string to)
    {
        if (Find(from) is not { } a || Find(to) is not { } b) return null;
        const double r = 3958.8;
        double Rad(double d) => d * Math.PI / 180;
        var dLat = Rad(b.Lat - a.Lat);
        var dLon = Rad(b.Lon - a.Lon);
        var h = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) + Math.Cos(Rad(a.Lat)) * Math.Cos(Rad(b.Lat)) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return (int)Math.Round(2 * r * Math.Asin(Math.Min(1, Math.Sqrt(h))));
    }
}

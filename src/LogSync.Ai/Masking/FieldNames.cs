namespace LogSync.Ai.Masking;

/// <summary>Maskelenen bilgi türü; yer tutucunun ön eki <see cref="MaskClasses.Prefix"/> ile bulunur.</summary>
public enum MaskClass
{
    Tckn, IdNumber, Customer, Number, Card, Iban, Gsm, Phone, Xdsl, Session, Email, Ip, Name, Address, Birth, Token, Secret,
}

/// <summary>Kullanıcının kapatabildiği maskeleme grupları; hepsi varsayılan açıktır. Şifre ve anahtarlar her zaman maskelenir.</summary>
public sealed record MaskingOptions
{
    public bool Identity { get; set; } = true;
    public bool Phone { get; set; } = true;
    public bool Session { get; set; } = true;
    public bool Email { get; set; } = true;
    public bool Ip { get; set; } = true;
    public bool Personal { get; set; } = true;

    public bool AllOn => Identity && Phone && Session && Email && Ip && Personal;

    public bool Covers(MaskClass c) => c switch
    {
        MaskClass.Tckn or MaskClass.IdNumber or MaskClass.Customer or MaskClass.Number or MaskClass.Card or MaskClass.Iban => Identity,
        MaskClass.Gsm or MaskClass.Phone or MaskClass.Xdsl => Phone,
        MaskClass.Session => Session,
        MaskClass.Email => Email,
        MaskClass.Ip => Ip,
        MaskClass.Name or MaskClass.Address or MaskClass.Birth => Personal,
        _ => true,
    };
}

public static class MaskClasses
{
    public static string Prefix(MaskClass c) => c switch
    {
        MaskClass.Tckn => "TCKN",
        MaskClass.IdNumber => "KIMLIK",
        MaskClass.Customer => "MUSTERI",
        MaskClass.Number => "NUMARA",
        MaskClass.Card => "KART",
        MaskClass.Iban => "IBAN",
        MaskClass.Gsm => "GSM",
        MaskClass.Phone => "TEL",
        MaskClass.Xdsl => "XDSL",
        MaskClass.Session => "SESSION",
        MaskClass.Email => "EPOSTA",
        MaskClass.Ip => "IP",
        MaskClass.Name => "AD",
        MaskClass.Address => "ADRES",
        MaskClass.Birth => "DOGUM",
        MaskClass.Token => "TOKEN",
        _ => "SIFRE",
    };

    public static bool IsSecret(MaskClass c) => c is MaskClass.Token or MaskClass.Secret;
}

/// <summary><paramref name="Generic"/>: "name", "ad" gibi tek başına kişi adı demek olmayan alan.</summary>
public readonly record struct FieldKind(MaskClass Class, bool Generic = false);

/// <summary>XML öğesi, JSON alanı ya da anahtar=değer adından bilgi türünü bulur.</summary>
public static class FieldNames
{
    private static readonly Dictionary<string, FieldKind> Exact = Build();

    private static Dictionary<string, FieldKind> Build()
    {
        var map = new Dictionary<string, FieldKind>(StringComparer.Ordinal);
        void Add(MaskClass c, string names, bool generic = false)
        {
            foreach (var n in names.Split(' ')) map[n] = new FieldKind(c, generic);
        }
        Add(MaskClass.Name, "ad adi isim name", generic: true);
        Add(MaskClass.Name, "soyad soyadi adsoyad adisoyadi isimsoyisim soyisim surname firstname lastname middlename fullname givenname familyname " +
            "customername musteriadi musterisoyadi musteriadsoyad anneadi babaadi mothername fathername maidenname kizliksoyadi annekizliksoyadi " +
            "mothermaidenname username kullaniciadi loginname contactname personname ownername aboneadi abonesoyadi displayname holdername cardholder yetkiliadi");
        Add(MaskClass.Address, "adres adresi address acikadres openaddress addressline addressline1 addressline2 fulladdress street streetname cadde sokak mahalle " +
            "kapino daireno binano postakodu postalcode postcode zipcode ikametgah");
        Add(MaskClass.Birth, "dogumtarihi birthdate dateofbirth birthday dob dogumyeri birthplace placeofbirth dogumgunu");
        Add(MaskClass.Tckn, "tckn tc tcno tcid tckimlik tckimlikno tckimlikno11 kimlikno kimliknumarasi vatandaslikno vatandasno identityno identitynumber nationalid nationalidentitynumber citizenid citizenshipnumber");
        Add(MaskClass.IdNumber, "vkn vergino vergikimlikno taxno taxnumber taxid passportno passportnumber pasaportno serino kimlikserino ykn");
        Add(MaskClass.Customer, "musterino musteriid musterinumarasi customerno customerid customernumber crmcustomerid subscriberid accountno accountnumber hesapno accountid faturano");
        Add(MaskClass.Card, "kartno kartnumarasi cardno cardnumber creditcard creditcardnumber creditcardno pan");
        Add(MaskClass.Iban, "iban ibanno ibannumber");
        Add(MaskClass.Gsm, "gsm gsmno gsmnumber msisdn ceptel ceptelefonu cepno mobile mobileno mobilenumber mobilephone cellphone");
        Add(MaskClass.Phone, "tel telno telefon telefonno phone phoneno phonenumber homephone workphone contactphone contactnumber sabittelefon faks fax");
        Add(MaskClass.Xdsl, "hizmetno hizmetnumarasi serviceno servicenumber aboneno subscriberno subscribernumber dslno santralno");
        Add(MaskClass.Email, "email emailaddress mail mailaddress eposta epostaadresi");
        Add(MaskClass.Session, "session sid sessionid jsessionid aspnetsessionid phpsessid sessionkey sessionno oturumid oturumno");
        Add(MaskClass.Token, "authorization proxyauthorization cookie setcookie jwt bearer xauthtoken assertion samlresponse");
        Add(MaskClass.Secret, "pwd pass pin pinkodu pincode puk otp cvv cvv2 cvc smskodu smscode otpcode dogrulamakodu verificationcode onaykodu clientsecret");
        return map;
    }

    /// <summary>Küçük harf, Türkçe harfler sadeleşmiş, ayraçsız biçim: "Doğum_Tarihi" → "dogumtarihi".</summary>
    public static string Normalize(string name)
    {
        int dot = name.LastIndexOfAny(['.', ':', '$']);
        Span<char> buffer = stackalloc char[Math.Min(name.Length, 100)];
        int n = 0;
        for (int i = dot + 1; i < name.Length && n < buffer.Length; i++)
        {
            char c = name[i];
            if (c is '_' or '-' or ' ' or '@') continue;
            buffer[n++] = c switch
            {
                'ı' or 'İ' or 'I' => 'i',
                'ğ' or 'Ğ' => 'g',
                'ş' or 'Ş' => 's',
                'ç' or 'Ç' => 'c',
                'ö' or 'Ö' => 'o',
                'ü' or 'Ü' => 'u',
                _ => char.ToLowerInvariant(c),
            };
        }
        return new string(buffer[..n]);
    }

    public static FieldKind? Classify(string name)
    {
        var n = Normalize(name);
        if (n.Length < 2) return null;
        if (Exact.TryGetValue(n, out var kind)) return kind;

        if (EndsWithAny(n, "type", "count", "length", "enabled", "expired", "expiry", "expires", "expiresin", "policy", "timeout", "required", "status", "url", "uri")
            || n is "publickeytoken") return null;
        if (ContainsAny(n, "password", "passwd", "parola", "sifre", "secret", "apikey", "accesskey", "privatekey", "credential")) return new(MaskClass.Secret);
        if (n.Contains("session") && ContainsAny(n, "id", "key", "token")) return new(MaskClass.Session);
        if (n.EndsWith("token") || n.EndsWith("cookie")) return new(MaskClass.Token);
        if (ContainsAny(n, "tckn", "tckimlik") || n.EndsWith("kimlikno")) return new(MaskClass.Tckn);
        if (ContainsAny(n, "gsm", "msisdn", "ceptel")) return new(MaskClass.Gsm);
        if (n.Contains("dsl") && (n.EndsWith("dsl") || n.EndsWith("no") || n.EndsWith("number"))) return new(MaskClass.Xdsl);
        if (EndsWithAny(n, "telefon", "telefonno", "telno", "phone", "phonenumber", "phoneno")) return new(MaskClass.Phone);
        if (EndsWithAny(n, "firstname", "lastname", "surname", "soyad", "soyadi", "adsoyad", "fullname", "customername", "musteriadi", "username", "kullaniciadi")) return new(MaskClass.Name);
        if (EndsWithAny(n, "birthdate", "dogumtarihi")) return new(MaskClass.Birth);
        if (EndsWithAny(n, "acikadres", "homeaddress", "customeraddress", "billingaddress", "deliveryaddress", "shippingaddress", "postaladdress",
                "installationaddress", "musteriadresi", "faturaadresi", "tesisadresi", "teslimatadresi", "evadresi", "isadresi")) return new(MaskClass.Address);
        if (EndsWithAny(n, "email", "eposta", "emailaddress")) return new(MaskClass.Email);
        if (n.EndsWith("iban")) return new(MaskClass.Iban);
        return null;
    }

    /// <summary>&lt;Key&gt;password&lt;/Key&gt;&lt;Value&gt;…&lt;/Value&gt; gibi çiftlerin ad tarafı.</summary>
    public static bool IsKeyHolder(string name) => Normalize(name) is "key" or "name" or "anahtar" or "paramname" or "parametername" or "fieldname" or "alanadi";

    public static bool IsValueHolder(string name) => Normalize(name) is "value" or "val" or "deger" or "paramvalue" or "parametervalue" or "fieldvalue";

    private static bool ContainsAny(string s, params ReadOnlySpan<string> parts)
    {
        foreach (var p in parts)
            if (s.Contains(p, StringComparison.Ordinal)) return true;
        return false;
    }

    private static bool EndsWithAny(string s, params ReadOnlySpan<string> parts)
    {
        foreach (var p in parts)
            if (s.EndsWith(p, StringComparison.Ordinal)) return true;
        return false;
    }
}

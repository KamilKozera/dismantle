// Dismantle - shader nakładki.
// Rysuje jeden pełnoekranowy trójkąt; dla każdego piksela liczy odległość (SDF)
// od najbliższego jasnego "okienka" (zaokrąglony prostokąt) i na tej podstawie
// dobiera przyciemnienie, miękką krawędź, obwódkę i poświatę.
// Wynik jest w formacie premultiplied alpha (wymagane przez DirectComposition).

#define MAX_HOLES 8

cbuffer Params : register(b0)
{
    float4 DimColor;      // rgb = kolor przyciemnienia, a = krycie (0..1)
    float4 BorderColor;   // rgb = kolor obwódki/poświaty, a = krycie (0..1)
    float2 Origin;        // lewy górny róg monitora w pikselach ekranu wirtualnego
    float  Feather;       // szerokość miękkiej krawędzi [px]
    float  BorderWidth;   // grubość obwódki [px]
    float  Glow;          // zasięg poświaty [px]
    float  HoleCount;     // liczba okienek
    float2 Padding;
    float4 Holes[MAX_HOLES];      // left, top, right, bottom [px ekranu wirtualnego]
    float4 HoleParams[MAX_HOLES]; // x = promień zaokrąglenia rogów [px]
};

struct VSOut
{
    float4 Position : SV_Position;
};

VSOut VSMain(uint id : SV_VertexID)
{
    // Trójkąt pokrywający cały ekran: (-1,1), (3,1), (-1,-3).
    float2 uv = float2((id << 1) & 2, id & 2);
    VSOut o;
    o.Position = float4(uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
    return o;
}

// Odległość ze znakiem od zaokrąglonego prostokąta (ujemna w środku).
float RoundRectDistance(float2 p, float2 center, float2 halfSize, float radius)
{
    radius = min(radius, min(halfSize.x, halfSize.y));
    float2 q = abs(p - center) - halfSize + radius;
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - radius;
}

float4 PSMain(VSOut input) : SV_Target
{
    float2 p = input.Position.xy + Origin;

    float d = 1e9;
    int count = (int)HoleCount;
    [unroll]
    for (int i = 0; i < MAX_HOLES; i++)
    {
        if (i < count)
        {
            float4 h = Holes[i];
            float2 center = (h.xy + h.zw) * 0.5;
            float2 halfSize = max((h.zw - h.xy) * 0.5, 0.0);
            d = min(d, RoundRectDistance(p, center, halfSize, HoleParams[i].x));
        }
    }

    // Przyciemnienie: 0 w środku okienka, rośnie do pełnego na szerokości Feather.
    float feather = max(Feather, 1.0);
    float dimAlpha = DimColor.a * smoothstep(0.0, feather, d);
    float3 color = DimColor.rgb * dimAlpha;
    float alpha = dimAlpha;

    if (BorderColor.a > 0.0 && count > 0)
    {
        float ring = 0.0;
        if (BorderWidth > 0.0)
        {
            // Pierścień od krawędzi okienka (d = 0) na zewnątrz do d = BorderWidth, z antyaliasingiem.
            ring = saturate(min(d + 0.5, BorderWidth - d + 0.5));
        }
        float glow = 0.0;
        if (Glow > 0.0 && d > 0.0)
        {
            float g = max(d - BorderWidth, 0.0) / Glow;
            glow = 0.65 * exp(-g * g * 2.5);
        }
        float borderAlpha = BorderColor.a * saturate(max(ring, glow));
        color = BorderColor.rgb * borderAlpha + color * (1.0 - borderAlpha);
        alpha = borderAlpha + alpha * (1.0 - borderAlpha);
    }

    return float4(color, alpha);
}

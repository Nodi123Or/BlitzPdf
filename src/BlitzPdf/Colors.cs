namespace BlitzPdf;

/// <summary>
/// Named colors: black, white, transparent and the Material Design palette
/// (<c>Colors.Blue.Medium</c>, <c>Colors.Grey.Lighten3</c>, <c>Colors.Red.Accent2</c>).
/// </summary>
public static class Colors
{
    /// <summary>Black, <c>#000000</c>.</summary>
    public static readonly Color Black = new(0, 0, 0);
    /// <summary>White, <c>#FFFFFF</c>.</summary>
    public static readonly Color White = new(255, 255, 255);
    /// <summary>Fully transparent (paints nothing); the same as <see cref="Color.Transparent"/>.</summary>
    public static readonly Color Transparent = Color.Transparent;

    /// <summary>Material Design Red: from the lightest (<c>Lighten5</c>) over <c>Medium</c> to the darkest (<c>Darken4</c>), and the accent shades.</summary>
    public static class Red
    {
        /// <summary><c>#FFEBEE</c>.</summary>
        public static readonly Color Lighten5 = new(0xFF, 0xEB, 0xEE);
        /// <summary><c>#FFCDD2</c>.</summary>
        public static readonly Color Lighten4 = new(0xFF, 0xCD, 0xD2);
        /// <summary><c>#EF9A9A</c>.</summary>
        public static readonly Color Lighten3 = new(0xEF, 0x9A, 0x9A);
        /// <summary><c>#E57373</c>.</summary>
        public static readonly Color Lighten2 = new(0xE5, 0x73, 0x73);
        /// <summary><c>#EF5350</c>.</summary>
        public static readonly Color Lighten1 = new(0xEF, 0x53, 0x50);
        /// <summary><c>#F44336</c>.</summary>
        public static readonly Color Medium = new(0xF4, 0x43, 0x36);
        /// <summary><c>#E53935</c>.</summary>
        public static readonly Color Darken1 = new(0xE5, 0x39, 0x35);
        /// <summary><c>#D32F2F</c>.</summary>
        public static readonly Color Darken2 = new(0xD3, 0x2F, 0x2F);
        /// <summary><c>#C62828</c>.</summary>
        public static readonly Color Darken3 = new(0xC6, 0x28, 0x28);
        /// <summary><c>#B71C1C</c>.</summary>
        public static readonly Color Darken4 = new(0xB7, 0x1C, 0x1C);
        /// <summary><c>#FF8A80</c>.</summary>
        public static readonly Color Accent1 = new(0xFF, 0x8A, 0x80);
        /// <summary><c>#FF5252</c>.</summary>
        public static readonly Color Accent2 = new(0xFF, 0x52, 0x52);
        /// <summary><c>#FF1744</c>.</summary>
        public static readonly Color Accent3 = new(0xFF, 0x17, 0x44);
        /// <summary><c>#D50000</c>.</summary>
        public static readonly Color Accent4 = new(0xD5, 0x00, 0x00);
    }

    /// <summary>Material Design Pink: from the lightest (<c>Lighten5</c>) over <c>Medium</c> to the darkest (<c>Darken4</c>), and the accent shades.</summary>
    public static class Pink
    {
        /// <summary><c>#FCE4EC</c>.</summary>
        public static readonly Color Lighten5 = new(0xFC, 0xE4, 0xEC);
        /// <summary><c>#F8BBD0</c>.</summary>
        public static readonly Color Lighten4 = new(0xF8, 0xBB, 0xD0);
        /// <summary><c>#F48FB1</c>.</summary>
        public static readonly Color Lighten3 = new(0xF4, 0x8F, 0xB1);
        /// <summary><c>#F06292</c>.</summary>
        public static readonly Color Lighten2 = new(0xF0, 0x62, 0x92);
        /// <summary><c>#EC407A</c>.</summary>
        public static readonly Color Lighten1 = new(0xEC, 0x40, 0x7A);
        /// <summary><c>#E91E63</c>.</summary>
        public static readonly Color Medium = new(0xE9, 0x1E, 0x63);
        /// <summary><c>#D81B60</c>.</summary>
        public static readonly Color Darken1 = new(0xD8, 0x1B, 0x60);
        /// <summary><c>#C2185B</c>.</summary>
        public static readonly Color Darken2 = new(0xC2, 0x18, 0x5B);
        /// <summary><c>#AD1457</c>.</summary>
        public static readonly Color Darken3 = new(0xAD, 0x14, 0x57);
        /// <summary><c>#880E4F</c>.</summary>
        public static readonly Color Darken4 = new(0x88, 0x0E, 0x4F);
        /// <summary><c>#FF80AB</c>.</summary>
        public static readonly Color Accent1 = new(0xFF, 0x80, 0xAB);
        /// <summary><c>#FF4081</c>.</summary>
        public static readonly Color Accent2 = new(0xFF, 0x40, 0x81);
        /// <summary><c>#F50057</c>.</summary>
        public static readonly Color Accent3 = new(0xF5, 0x00, 0x57);
        /// <summary><c>#C51162</c>.</summary>
        public static readonly Color Accent4 = new(0xC5, 0x11, 0x62);
    }

    /// <summary>Material Design Purple: from the lightest (<c>Lighten5</c>) over <c>Medium</c> to the darkest (<c>Darken4</c>), and the accent shades.</summary>
    public static class Purple
    {
        /// <summary><c>#F3E5F5</c>.</summary>
        public static readonly Color Lighten5 = new(0xF3, 0xE5, 0xF5);
        /// <summary><c>#E1BEE7</c>.</summary>
        public static readonly Color Lighten4 = new(0xE1, 0xBE, 0xE7);
        /// <summary><c>#CE93D8</c>.</summary>
        public static readonly Color Lighten3 = new(0xCE, 0x93, 0xD8);
        /// <summary><c>#BA68C8</c>.</summary>
        public static readonly Color Lighten2 = new(0xBA, 0x68, 0xC8);
        /// <summary><c>#AB47BC</c>.</summary>
        public static readonly Color Lighten1 = new(0xAB, 0x47, 0xBC);
        /// <summary><c>#9C27B0</c>.</summary>
        public static readonly Color Medium = new(0x9C, 0x27, 0xB0);
        /// <summary><c>#8E24AA</c>.</summary>
        public static readonly Color Darken1 = new(0x8E, 0x24, 0xAA);
        /// <summary><c>#7B1FA2</c>.</summary>
        public static readonly Color Darken2 = new(0x7B, 0x1F, 0xA2);
        /// <summary><c>#6A1B9A</c>.</summary>
        public static readonly Color Darken3 = new(0x6A, 0x1B, 0x9A);
        /// <summary><c>#4A148C</c>.</summary>
        public static readonly Color Darken4 = new(0x4A, 0x14, 0x8C);
        /// <summary><c>#EA80FC</c>.</summary>
        public static readonly Color Accent1 = new(0xEA, 0x80, 0xFC);
        /// <summary><c>#E040FB</c>.</summary>
        public static readonly Color Accent2 = new(0xE0, 0x40, 0xFB);
        /// <summary><c>#D500F9</c>.</summary>
        public static readonly Color Accent3 = new(0xD5, 0x00, 0xF9);
        /// <summary><c>#AA00FF</c>.</summary>
        public static readonly Color Accent4 = new(0xAA, 0x00, 0xFF);
    }

    /// <summary>Material Design DeepPurple: from the lightest (<c>Lighten5</c>) over <c>Medium</c> to the darkest (<c>Darken4</c>), and the accent shades.</summary>
    public static class DeepPurple
    {
        /// <summary><c>#EDE7F6</c>.</summary>
        public static readonly Color Lighten5 = new(0xED, 0xE7, 0xF6);
        /// <summary><c>#D1C4E9</c>.</summary>
        public static readonly Color Lighten4 = new(0xD1, 0xC4, 0xE9);
        /// <summary><c>#B39DDB</c>.</summary>
        public static readonly Color Lighten3 = new(0xB3, 0x9D, 0xDB);
        /// <summary><c>#9575CD</c>.</summary>
        public static readonly Color Lighten2 = new(0x95, 0x75, 0xCD);
        /// <summary><c>#7E57C2</c>.</summary>
        public static readonly Color Lighten1 = new(0x7E, 0x57, 0xC2);
        /// <summary><c>#673AB7</c>.</summary>
        public static readonly Color Medium = new(0x67, 0x3A, 0xB7);
        /// <summary><c>#5E35B1</c>.</summary>
        public static readonly Color Darken1 = new(0x5E, 0x35, 0xB1);
        /// <summary><c>#512DA8</c>.</summary>
        public static readonly Color Darken2 = new(0x51, 0x2D, 0xA8);
        /// <summary><c>#4527A0</c>.</summary>
        public static readonly Color Darken3 = new(0x45, 0x27, 0xA0);
        /// <summary><c>#311B92</c>.</summary>
        public static readonly Color Darken4 = new(0x31, 0x1B, 0x92);
        /// <summary><c>#B388FF</c>.</summary>
        public static readonly Color Accent1 = new(0xB3, 0x88, 0xFF);
        /// <summary><c>#7C4DFF</c>.</summary>
        public static readonly Color Accent2 = new(0x7C, 0x4D, 0xFF);
        /// <summary><c>#651FFF</c>.</summary>
        public static readonly Color Accent3 = new(0x65, 0x1F, 0xFF);
        /// <summary><c>#6200EA</c>.</summary>
        public static readonly Color Accent4 = new(0x62, 0x00, 0xEA);
    }

    /// <summary>Material Design Indigo: from the lightest (<c>Lighten5</c>) over <c>Medium</c> to the darkest (<c>Darken4</c>), and the accent shades.</summary>
    public static class Indigo
    {
        /// <summary><c>#E8EAF6</c>.</summary>
        public static readonly Color Lighten5 = new(0xE8, 0xEA, 0xF6);
        /// <summary><c>#C5CAE9</c>.</summary>
        public static readonly Color Lighten4 = new(0xC5, 0xCA, 0xE9);
        /// <summary><c>#9FA8DA</c>.</summary>
        public static readonly Color Lighten3 = new(0x9F, 0xA8, 0xDA);
        /// <summary><c>#7986CB</c>.</summary>
        public static readonly Color Lighten2 = new(0x79, 0x86, 0xCB);
        /// <summary><c>#5C6BC0</c>.</summary>
        public static readonly Color Lighten1 = new(0x5C, 0x6B, 0xC0);
        /// <summary><c>#3F51B5</c>.</summary>
        public static readonly Color Medium = new(0x3F, 0x51, 0xB5);
        /// <summary><c>#3949AB</c>.</summary>
        public static readonly Color Darken1 = new(0x39, 0x49, 0xAB);
        /// <summary><c>#303F9F</c>.</summary>
        public static readonly Color Darken2 = new(0x30, 0x3F, 0x9F);
        /// <summary><c>#283593</c>.</summary>
        public static readonly Color Darken3 = new(0x28, 0x35, 0x93);
        /// <summary><c>#1A237E</c>.</summary>
        public static readonly Color Darken4 = new(0x1A, 0x23, 0x7E);
        /// <summary><c>#8C9EFF</c>.</summary>
        public static readonly Color Accent1 = new(0x8C, 0x9E, 0xFF);
        /// <summary><c>#536DFE</c>.</summary>
        public static readonly Color Accent2 = new(0x53, 0x6D, 0xFE);
        /// <summary><c>#3D5AFE</c>.</summary>
        public static readonly Color Accent3 = new(0x3D, 0x5A, 0xFE);
        /// <summary><c>#304FFE</c>.</summary>
        public static readonly Color Accent4 = new(0x30, 0x4F, 0xFE);
    }

    /// <summary>Material Design Blue: from the lightest (<c>Lighten5</c>) over <c>Medium</c> to the darkest (<c>Darken4</c>), and the accent shades.</summary>
    public static class Blue
    {
        /// <summary><c>#E3F2FD</c>.</summary>
        public static readonly Color Lighten5 = new(0xE3, 0xF2, 0xFD);
        /// <summary><c>#BBDEFB</c>.</summary>
        public static readonly Color Lighten4 = new(0xBB, 0xDE, 0xFB);
        /// <summary><c>#90CAF9</c>.</summary>
        public static readonly Color Lighten3 = new(0x90, 0xCA, 0xF9);
        /// <summary><c>#64B5F6</c>.</summary>
        public static readonly Color Lighten2 = new(0x64, 0xB5, 0xF6);
        /// <summary><c>#42A5F5</c>.</summary>
        public static readonly Color Lighten1 = new(0x42, 0xA5, 0xF5);
        /// <summary><c>#2196F3</c>.</summary>
        public static readonly Color Medium = new(0x21, 0x96, 0xF3);
        /// <summary><c>#1E88E5</c>.</summary>
        public static readonly Color Darken1 = new(0x1E, 0x88, 0xE5);
        /// <summary><c>#1976D2</c>.</summary>
        public static readonly Color Darken2 = new(0x19, 0x76, 0xD2);
        /// <summary><c>#1565C0</c>.</summary>
        public static readonly Color Darken3 = new(0x15, 0x65, 0xC0);
        /// <summary><c>#0D47A1</c>.</summary>
        public static readonly Color Darken4 = new(0x0D, 0x47, 0xA1);
        /// <summary><c>#82B1FF</c>.</summary>
        public static readonly Color Accent1 = new(0x82, 0xB1, 0xFF);
        /// <summary><c>#448AFF</c>.</summary>
        public static readonly Color Accent2 = new(0x44, 0x8A, 0xFF);
        /// <summary><c>#2979FF</c>.</summary>
        public static readonly Color Accent3 = new(0x29, 0x79, 0xFF);
        /// <summary><c>#2962FF</c>.</summary>
        public static readonly Color Accent4 = new(0x29, 0x62, 0xFF);
    }

    /// <summary>Material Design LightBlue: from the lightest (<c>Lighten5</c>) over <c>Medium</c> to the darkest (<c>Darken4</c>), and the accent shades.</summary>
    public static class LightBlue
    {
        /// <summary><c>#E1F5FE</c>.</summary>
        public static readonly Color Lighten5 = new(0xE1, 0xF5, 0xFE);
        /// <summary><c>#B3E5FC</c>.</summary>
        public static readonly Color Lighten4 = new(0xB3, 0xE5, 0xFC);
        /// <summary><c>#81D4FA</c>.</summary>
        public static readonly Color Lighten3 = new(0x81, 0xD4, 0xFA);
        /// <summary><c>#4FC3F7</c>.</summary>
        public static readonly Color Lighten2 = new(0x4F, 0xC3, 0xF7);
        /// <summary><c>#29B6F6</c>.</summary>
        public static readonly Color Lighten1 = new(0x29, 0xB6, 0xF6);
        /// <summary><c>#03A9F4</c>.</summary>
        public static readonly Color Medium = new(0x03, 0xA9, 0xF4);
        /// <summary><c>#039BE5</c>.</summary>
        public static readonly Color Darken1 = new(0x03, 0x9B, 0xE5);
        /// <summary><c>#0288D1</c>.</summary>
        public static readonly Color Darken2 = new(0x02, 0x88, 0xD1);
        /// <summary><c>#0277BD</c>.</summary>
        public static readonly Color Darken3 = new(0x02, 0x77, 0xBD);
        /// <summary><c>#01579B</c>.</summary>
        public static readonly Color Darken4 = new(0x01, 0x57, 0x9B);
        /// <summary><c>#80D8FF</c>.</summary>
        public static readonly Color Accent1 = new(0x80, 0xD8, 0xFF);
        /// <summary><c>#40C4FF</c>.</summary>
        public static readonly Color Accent2 = new(0x40, 0xC4, 0xFF);
        /// <summary><c>#00B0FF</c>.</summary>
        public static readonly Color Accent3 = new(0x00, 0xB0, 0xFF);
        /// <summary><c>#0091EA</c>.</summary>
        public static readonly Color Accent4 = new(0x00, 0x91, 0xEA);
    }

    /// <summary>Material Design Cyan: from the lightest (<c>Lighten5</c>) over <c>Medium</c> to the darkest (<c>Darken4</c>), and the accent shades.</summary>
    public static class Cyan
    {
        /// <summary><c>#E0F7FA</c>.</summary>
        public static readonly Color Lighten5 = new(0xE0, 0xF7, 0xFA);
        /// <summary><c>#B2EBF2</c>.</summary>
        public static readonly Color Lighten4 = new(0xB2, 0xEB, 0xF2);
        /// <summary><c>#80DEEA</c>.</summary>
        public static readonly Color Lighten3 = new(0x80, 0xDE, 0xEA);
        /// <summary><c>#4DD0E1</c>.</summary>
        public static readonly Color Lighten2 = new(0x4D, 0xD0, 0xE1);
        /// <summary><c>#26C6DA</c>.</summary>
        public static readonly Color Lighten1 = new(0x26, 0xC6, 0xDA);
        /// <summary><c>#00BCD4</c>.</summary>
        public static readonly Color Medium = new(0x00, 0xBC, 0xD4);
        /// <summary><c>#00ACC1</c>.</summary>
        public static readonly Color Darken1 = new(0x00, 0xAC, 0xC1);
        /// <summary><c>#0097A7</c>.</summary>
        public static readonly Color Darken2 = new(0x00, 0x97, 0xA7);
        /// <summary><c>#00838F</c>.</summary>
        public static readonly Color Darken3 = new(0x00, 0x83, 0x8F);
        /// <summary><c>#006064</c>.</summary>
        public static readonly Color Darken4 = new(0x00, 0x60, 0x64);
        /// <summary><c>#84FFFF</c>.</summary>
        public static readonly Color Accent1 = new(0x84, 0xFF, 0xFF);
        /// <summary><c>#18FFFF</c>.</summary>
        public static readonly Color Accent2 = new(0x18, 0xFF, 0xFF);
        /// <summary><c>#00E5FF</c>.</summary>
        public static readonly Color Accent3 = new(0x00, 0xE5, 0xFF);
        /// <summary><c>#00B8D4</c>.</summary>
        public static readonly Color Accent4 = new(0x00, 0xB8, 0xD4);
    }

    /// <summary>Material Design Teal: from the lightest (<c>Lighten5</c>) over <c>Medium</c> to the darkest (<c>Darken4</c>), and the accent shades.</summary>
    public static class Teal
    {
        /// <summary><c>#E0F2F1</c>.</summary>
        public static readonly Color Lighten5 = new(0xE0, 0xF2, 0xF1);
        /// <summary><c>#B2DFDB</c>.</summary>
        public static readonly Color Lighten4 = new(0xB2, 0xDF, 0xDB);
        /// <summary><c>#80CBC4</c>.</summary>
        public static readonly Color Lighten3 = new(0x80, 0xCB, 0xC4);
        /// <summary><c>#4DB6AC</c>.</summary>
        public static readonly Color Lighten2 = new(0x4D, 0xB6, 0xAC);
        /// <summary><c>#26A69A</c>.</summary>
        public static readonly Color Lighten1 = new(0x26, 0xA6, 0x9A);
        /// <summary><c>#009688</c>.</summary>
        public static readonly Color Medium = new(0x00, 0x96, 0x88);
        /// <summary><c>#00897B</c>.</summary>
        public static readonly Color Darken1 = new(0x00, 0x89, 0x7B);
        /// <summary><c>#00796B</c>.</summary>
        public static readonly Color Darken2 = new(0x00, 0x79, 0x6B);
        /// <summary><c>#00695C</c>.</summary>
        public static readonly Color Darken3 = new(0x00, 0x69, 0x5C);
        /// <summary><c>#004D40</c>.</summary>
        public static readonly Color Darken4 = new(0x00, 0x4D, 0x40);
        /// <summary><c>#A7FFEB</c>.</summary>
        public static readonly Color Accent1 = new(0xA7, 0xFF, 0xEB);
        /// <summary><c>#64FFDA</c>.</summary>
        public static readonly Color Accent2 = new(0x64, 0xFF, 0xDA);
        /// <summary><c>#1DE9B6</c>.</summary>
        public static readonly Color Accent3 = new(0x1D, 0xE9, 0xB6);
        /// <summary><c>#00BFA5</c>.</summary>
        public static readonly Color Accent4 = new(0x00, 0xBF, 0xA5);
    }

    /// <summary>Material Design Green: from the lightest (<c>Lighten5</c>) over <c>Medium</c> to the darkest (<c>Darken4</c>), and the accent shades.</summary>
    public static class Green
    {
        /// <summary><c>#E8F5E9</c>.</summary>
        public static readonly Color Lighten5 = new(0xE8, 0xF5, 0xE9);
        /// <summary><c>#C8E6C9</c>.</summary>
        public static readonly Color Lighten4 = new(0xC8, 0xE6, 0xC9);
        /// <summary><c>#A5D6A7</c>.</summary>
        public static readonly Color Lighten3 = new(0xA5, 0xD6, 0xA7);
        /// <summary><c>#81C784</c>.</summary>
        public static readonly Color Lighten2 = new(0x81, 0xC7, 0x84);
        /// <summary><c>#66BB6A</c>.</summary>
        public static readonly Color Lighten1 = new(0x66, 0xBB, 0x6A);
        /// <summary><c>#4CAF50</c>.</summary>
        public static readonly Color Medium = new(0x4C, 0xAF, 0x50);
        /// <summary><c>#43A047</c>.</summary>
        public static readonly Color Darken1 = new(0x43, 0xA0, 0x47);
        /// <summary><c>#388E3C</c>.</summary>
        public static readonly Color Darken2 = new(0x38, 0x8E, 0x3C);
        /// <summary><c>#2E7D32</c>.</summary>
        public static readonly Color Darken3 = new(0x2E, 0x7D, 0x32);
        /// <summary><c>#1B5E20</c>.</summary>
        public static readonly Color Darken4 = new(0x1B, 0x5E, 0x20);
        /// <summary><c>#B9F6CA</c>.</summary>
        public static readonly Color Accent1 = new(0xB9, 0xF6, 0xCA);
        /// <summary><c>#69F0AE</c>.</summary>
        public static readonly Color Accent2 = new(0x69, 0xF0, 0xAE);
        /// <summary><c>#00E676</c>.</summary>
        public static readonly Color Accent3 = new(0x00, 0xE6, 0x76);
        /// <summary><c>#00C853</c>.</summary>
        public static readonly Color Accent4 = new(0x00, 0xC8, 0x53);
    }

    /// <summary>Material Design LightGreen: from the lightest (<c>Lighten5</c>) over <c>Medium</c> to the darkest (<c>Darken4</c>), and the accent shades.</summary>
    public static class LightGreen
    {
        /// <summary><c>#F1F8E9</c>.</summary>
        public static readonly Color Lighten5 = new(0xF1, 0xF8, 0xE9);
        /// <summary><c>#DCEDC8</c>.</summary>
        public static readonly Color Lighten4 = new(0xDC, 0xED, 0xC8);
        /// <summary><c>#C5E1A5</c>.</summary>
        public static readonly Color Lighten3 = new(0xC5, 0xE1, 0xA5);
        /// <summary><c>#AED581</c>.</summary>
        public static readonly Color Lighten2 = new(0xAE, 0xD5, 0x81);
        /// <summary><c>#9CCC65</c>.</summary>
        public static readonly Color Lighten1 = new(0x9C, 0xCC, 0x65);
        /// <summary><c>#8BC34A</c>.</summary>
        public static readonly Color Medium = new(0x8B, 0xC3, 0x4A);
        /// <summary><c>#7CB342</c>.</summary>
        public static readonly Color Darken1 = new(0x7C, 0xB3, 0x42);
        /// <summary><c>#689F38</c>.</summary>
        public static readonly Color Darken2 = new(0x68, 0x9F, 0x38);
        /// <summary><c>#558B2F</c>.</summary>
        public static readonly Color Darken3 = new(0x55, 0x8B, 0x2F);
        /// <summary><c>#33691E</c>.</summary>
        public static readonly Color Darken4 = new(0x33, 0x69, 0x1E);
        /// <summary><c>#CCFF90</c>.</summary>
        public static readonly Color Accent1 = new(0xCC, 0xFF, 0x90);
        /// <summary><c>#B2FF59</c>.</summary>
        public static readonly Color Accent2 = new(0xB2, 0xFF, 0x59);
        /// <summary><c>#76FF03</c>.</summary>
        public static readonly Color Accent3 = new(0x76, 0xFF, 0x03);
        /// <summary><c>#64DD17</c>.</summary>
        public static readonly Color Accent4 = new(0x64, 0xDD, 0x17);
    }

    /// <summary>Material Design Lime: from the lightest (<c>Lighten5</c>) over <c>Medium</c> to the darkest (<c>Darken4</c>), and the accent shades.</summary>
    public static class Lime
    {
        /// <summary><c>#F9FBE7</c>.</summary>
        public static readonly Color Lighten5 = new(0xF9, 0xFB, 0xE7);
        /// <summary><c>#F0F4C3</c>.</summary>
        public static readonly Color Lighten4 = new(0xF0, 0xF4, 0xC3);
        /// <summary><c>#E6EE9C</c>.</summary>
        public static readonly Color Lighten3 = new(0xE6, 0xEE, 0x9C);
        /// <summary><c>#DCE775</c>.</summary>
        public static readonly Color Lighten2 = new(0xDC, 0xE7, 0x75);
        /// <summary><c>#D4E157</c>.</summary>
        public static readonly Color Lighten1 = new(0xD4, 0xE1, 0x57);
        /// <summary><c>#CDDC39</c>.</summary>
        public static readonly Color Medium = new(0xCD, 0xDC, 0x39);
        /// <summary><c>#C0CA33</c>.</summary>
        public static readonly Color Darken1 = new(0xC0, 0xCA, 0x33);
        /// <summary><c>#AFB42B</c>.</summary>
        public static readonly Color Darken2 = new(0xAF, 0xB4, 0x2B);
        /// <summary><c>#9E9D24</c>.</summary>
        public static readonly Color Darken3 = new(0x9E, 0x9D, 0x24);
        /// <summary><c>#827717</c>.</summary>
        public static readonly Color Darken4 = new(0x82, 0x77, 0x17);
        /// <summary><c>#F4FF81</c>.</summary>
        public static readonly Color Accent1 = new(0xF4, 0xFF, 0x81);
        /// <summary><c>#EEFF41</c>.</summary>
        public static readonly Color Accent2 = new(0xEE, 0xFF, 0x41);
        /// <summary><c>#C6FF00</c>.</summary>
        public static readonly Color Accent3 = new(0xC6, 0xFF, 0x00);
        /// <summary><c>#AEEA00</c>.</summary>
        public static readonly Color Accent4 = new(0xAE, 0xEA, 0x00);
    }

    /// <summary>Material Design Yellow: from the lightest (<c>Lighten5</c>) over <c>Medium</c> to the darkest (<c>Darken4</c>), and the accent shades.</summary>
    public static class Yellow
    {
        /// <summary><c>#FFFDE7</c>.</summary>
        public static readonly Color Lighten5 = new(0xFF, 0xFD, 0xE7);
        /// <summary><c>#FFF9C4</c>.</summary>
        public static readonly Color Lighten4 = new(0xFF, 0xF9, 0xC4);
        /// <summary><c>#FFF59D</c>.</summary>
        public static readonly Color Lighten3 = new(0xFF, 0xF5, 0x9D);
        /// <summary><c>#FFF176</c>.</summary>
        public static readonly Color Lighten2 = new(0xFF, 0xF1, 0x76);
        /// <summary><c>#FFEE58</c>.</summary>
        public static readonly Color Lighten1 = new(0xFF, 0xEE, 0x58);
        /// <summary><c>#FFEB3B</c>.</summary>
        public static readonly Color Medium = new(0xFF, 0xEB, 0x3B);
        /// <summary><c>#FDD835</c>.</summary>
        public static readonly Color Darken1 = new(0xFD, 0xD8, 0x35);
        /// <summary><c>#FBC02D</c>.</summary>
        public static readonly Color Darken2 = new(0xFB, 0xC0, 0x2D);
        /// <summary><c>#F9A825</c>.</summary>
        public static readonly Color Darken3 = new(0xF9, 0xA8, 0x25);
        /// <summary><c>#F57F17</c>.</summary>
        public static readonly Color Darken4 = new(0xF5, 0x7F, 0x17);
        /// <summary><c>#FFFF8D</c>.</summary>
        public static readonly Color Accent1 = new(0xFF, 0xFF, 0x8D);
        /// <summary><c>#FFFF00</c>.</summary>
        public static readonly Color Accent2 = new(0xFF, 0xFF, 0x00);
        /// <summary><c>#FFEA00</c>.</summary>
        public static readonly Color Accent3 = new(0xFF, 0xEA, 0x00);
        /// <summary><c>#FFD600</c>.</summary>
        public static readonly Color Accent4 = new(0xFF, 0xD6, 0x00);
    }

    /// <summary>Material Design Amber: from the lightest (<c>Lighten5</c>) over <c>Medium</c> to the darkest (<c>Darken4</c>), and the accent shades.</summary>
    public static class Amber
    {
        /// <summary><c>#FFF8E1</c>.</summary>
        public static readonly Color Lighten5 = new(0xFF, 0xF8, 0xE1);
        /// <summary><c>#FFECB3</c>.</summary>
        public static readonly Color Lighten4 = new(0xFF, 0xEC, 0xB3);
        /// <summary><c>#FFE082</c>.</summary>
        public static readonly Color Lighten3 = new(0xFF, 0xE0, 0x82);
        /// <summary><c>#FFD54F</c>.</summary>
        public static readonly Color Lighten2 = new(0xFF, 0xD5, 0x4F);
        /// <summary><c>#FFCA28</c>.</summary>
        public static readonly Color Lighten1 = new(0xFF, 0xCA, 0x28);
        /// <summary><c>#FFC107</c>.</summary>
        public static readonly Color Medium = new(0xFF, 0xC1, 0x07);
        /// <summary><c>#FFB300</c>.</summary>
        public static readonly Color Darken1 = new(0xFF, 0xB3, 0x00);
        /// <summary><c>#FFA000</c>.</summary>
        public static readonly Color Darken2 = new(0xFF, 0xA0, 0x00);
        /// <summary><c>#FF8F00</c>.</summary>
        public static readonly Color Darken3 = new(0xFF, 0x8F, 0x00);
        /// <summary><c>#FF6F00</c>.</summary>
        public static readonly Color Darken4 = new(0xFF, 0x6F, 0x00);
        /// <summary><c>#FFE57F</c>.</summary>
        public static readonly Color Accent1 = new(0xFF, 0xE5, 0x7F);
        /// <summary><c>#FFD740</c>.</summary>
        public static readonly Color Accent2 = new(0xFF, 0xD7, 0x40);
        /// <summary><c>#FFC400</c>.</summary>
        public static readonly Color Accent3 = new(0xFF, 0xC4, 0x00);
        /// <summary><c>#FFAB00</c>.</summary>
        public static readonly Color Accent4 = new(0xFF, 0xAB, 0x00);
    }

    /// <summary>Material Design Orange: from the lightest (<c>Lighten5</c>) over <c>Medium</c> to the darkest (<c>Darken4</c>), and the accent shades.</summary>
    public static class Orange
    {
        /// <summary><c>#FFF3E0</c>.</summary>
        public static readonly Color Lighten5 = new(0xFF, 0xF3, 0xE0);
        /// <summary><c>#FFE0B2</c>.</summary>
        public static readonly Color Lighten4 = new(0xFF, 0xE0, 0xB2);
        /// <summary><c>#FFCC80</c>.</summary>
        public static readonly Color Lighten3 = new(0xFF, 0xCC, 0x80);
        /// <summary><c>#FFB74D</c>.</summary>
        public static readonly Color Lighten2 = new(0xFF, 0xB7, 0x4D);
        /// <summary><c>#FFA726</c>.</summary>
        public static readonly Color Lighten1 = new(0xFF, 0xA7, 0x26);
        /// <summary><c>#FF9800</c>.</summary>
        public static readonly Color Medium = new(0xFF, 0x98, 0x00);
        /// <summary><c>#FB8C00</c>.</summary>
        public static readonly Color Darken1 = new(0xFB, 0x8C, 0x00);
        /// <summary><c>#F57C00</c>.</summary>
        public static readonly Color Darken2 = new(0xF5, 0x7C, 0x00);
        /// <summary><c>#EF6C00</c>.</summary>
        public static readonly Color Darken3 = new(0xEF, 0x6C, 0x00);
        /// <summary><c>#E65100</c>.</summary>
        public static readonly Color Darken4 = new(0xE6, 0x51, 0x00);
        /// <summary><c>#FFD180</c>.</summary>
        public static readonly Color Accent1 = new(0xFF, 0xD1, 0x80);
        /// <summary><c>#FFAB40</c>.</summary>
        public static readonly Color Accent2 = new(0xFF, 0xAB, 0x40);
        /// <summary><c>#FF9100</c>.</summary>
        public static readonly Color Accent3 = new(0xFF, 0x91, 0x00);
        /// <summary><c>#FF6D00</c>.</summary>
        public static readonly Color Accent4 = new(0xFF, 0x6D, 0x00);
    }

    /// <summary>Material Design DeepOrange: from the lightest (<c>Lighten5</c>) over <c>Medium</c> to the darkest (<c>Darken4</c>), and the accent shades.</summary>
    public static class DeepOrange
    {
        /// <summary><c>#FBE9E7</c>.</summary>
        public static readonly Color Lighten5 = new(0xFB, 0xE9, 0xE7);
        /// <summary><c>#FFCCBC</c>.</summary>
        public static readonly Color Lighten4 = new(0xFF, 0xCC, 0xBC);
        /// <summary><c>#FFAB91</c>.</summary>
        public static readonly Color Lighten3 = new(0xFF, 0xAB, 0x91);
        /// <summary><c>#FF8A65</c>.</summary>
        public static readonly Color Lighten2 = new(0xFF, 0x8A, 0x65);
        /// <summary><c>#FF7043</c>.</summary>
        public static readonly Color Lighten1 = new(0xFF, 0x70, 0x43);
        /// <summary><c>#FF5722</c>.</summary>
        public static readonly Color Medium = new(0xFF, 0x57, 0x22);
        /// <summary><c>#F4511E</c>.</summary>
        public static readonly Color Darken1 = new(0xF4, 0x51, 0x1E);
        /// <summary><c>#E64A19</c>.</summary>
        public static readonly Color Darken2 = new(0xE6, 0x4A, 0x19);
        /// <summary><c>#D84315</c>.</summary>
        public static readonly Color Darken3 = new(0xD8, 0x43, 0x15);
        /// <summary><c>#BF360C</c>.</summary>
        public static readonly Color Darken4 = new(0xBF, 0x36, 0x0C);
        /// <summary><c>#FF9E80</c>.</summary>
        public static readonly Color Accent1 = new(0xFF, 0x9E, 0x80);
        /// <summary><c>#FF6E40</c>.</summary>
        public static readonly Color Accent2 = new(0xFF, 0x6E, 0x40);
        /// <summary><c>#FF3D00</c>.</summary>
        public static readonly Color Accent3 = new(0xFF, 0x3D, 0x00);
        /// <summary><c>#DD2C00</c>.</summary>
        public static readonly Color Accent4 = new(0xDD, 0x2C, 0x00);
    }

    /// <summary>Material Design Brown: from the lightest (<c>Lighten5</c>) over <c>Medium</c> to the darkest (<c>Darken4</c>).</summary>
    public static class Brown
    {
        /// <summary><c>#EFEBE9</c>.</summary>
        public static readonly Color Lighten5 = new(0xEF, 0xEB, 0xE9);
        /// <summary><c>#D7CCC8</c>.</summary>
        public static readonly Color Lighten4 = new(0xD7, 0xCC, 0xC8);
        /// <summary><c>#BCAAA4</c>.</summary>
        public static readonly Color Lighten3 = new(0xBC, 0xAA, 0xA4);
        /// <summary><c>#A1887F</c>.</summary>
        public static readonly Color Lighten2 = new(0xA1, 0x88, 0x7F);
        /// <summary><c>#8D6E63</c>.</summary>
        public static readonly Color Lighten1 = new(0x8D, 0x6E, 0x63);
        /// <summary><c>#795548</c>.</summary>
        public static readonly Color Medium = new(0x79, 0x55, 0x48);
        /// <summary><c>#6D4C41</c>.</summary>
        public static readonly Color Darken1 = new(0x6D, 0x4C, 0x41);
        /// <summary><c>#5D4037</c>.</summary>
        public static readonly Color Darken2 = new(0x5D, 0x40, 0x37);
        /// <summary><c>#4E342E</c>.</summary>
        public static readonly Color Darken3 = new(0x4E, 0x34, 0x2E);
        /// <summary><c>#3E2723</c>.</summary>
        public static readonly Color Darken4 = new(0x3E, 0x27, 0x23);
    }

    /// <summary>Material Design Grey: from the lightest (<c>Lighten5</c>) over <c>Medium</c> to the darkest (<c>Darken4</c>).</summary>
    public static class Grey
    {
        /// <summary><c>#FAFAFA</c>.</summary>
        public static readonly Color Lighten5 = new(0xFA, 0xFA, 0xFA);
        /// <summary><c>#F5F5F5</c>.</summary>
        public static readonly Color Lighten4 = new(0xF5, 0xF5, 0xF5);
        /// <summary><c>#EEEEEE</c>.</summary>
        public static readonly Color Lighten3 = new(0xEE, 0xEE, 0xEE);
        /// <summary><c>#E0E0E0</c>.</summary>
        public static readonly Color Lighten2 = new(0xE0, 0xE0, 0xE0);
        /// <summary><c>#BDBDBD</c>.</summary>
        public static readonly Color Lighten1 = new(0xBD, 0xBD, 0xBD);
        /// <summary><c>#9E9E9E</c>.</summary>
        public static readonly Color Medium = new(0x9E, 0x9E, 0x9E);
        /// <summary><c>#757575</c>.</summary>
        public static readonly Color Darken1 = new(0x75, 0x75, 0x75);
        /// <summary><c>#616161</c>.</summary>
        public static readonly Color Darken2 = new(0x61, 0x61, 0x61);
        /// <summary><c>#424242</c>.</summary>
        public static readonly Color Darken3 = new(0x42, 0x42, 0x42);
        /// <summary><c>#212121</c>.</summary>
        public static readonly Color Darken4 = new(0x21, 0x21, 0x21);
    }

    /// <summary>Material Design BlueGrey: from the lightest (<c>Lighten5</c>) over <c>Medium</c> to the darkest (<c>Darken4</c>).</summary>
    public static class BlueGrey
    {
        /// <summary><c>#ECEFF1</c>.</summary>
        public static readonly Color Lighten5 = new(0xEC, 0xEF, 0xF1);
        /// <summary><c>#CFD8DC</c>.</summary>
        public static readonly Color Lighten4 = new(0xCF, 0xD8, 0xDC);
        /// <summary><c>#B0BEC5</c>.</summary>
        public static readonly Color Lighten3 = new(0xB0, 0xBE, 0xC5);
        /// <summary><c>#90A4AE</c>.</summary>
        public static readonly Color Lighten2 = new(0x90, 0xA4, 0xAE);
        /// <summary><c>#78909C</c>.</summary>
        public static readonly Color Lighten1 = new(0x78, 0x90, 0x9C);
        /// <summary><c>#607D8B</c>.</summary>
        public static readonly Color Medium = new(0x60, 0x7D, 0x8B);
        /// <summary><c>#546E7A</c>.</summary>
        public static readonly Color Darken1 = new(0x54, 0x6E, 0x7A);
        /// <summary><c>#455A64</c>.</summary>
        public static readonly Color Darken2 = new(0x45, 0x5A, 0x64);
        /// <summary><c>#37474F</c>.</summary>
        public static readonly Color Darken3 = new(0x37, 0x47, 0x4F);
        /// <summary><c>#263238</c>.</summary>
        public static readonly Color Darken4 = new(0x26, 0x32, 0x38);
    }
}

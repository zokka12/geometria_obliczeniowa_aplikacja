using System;
using System.Drawing;

namespace projekt_bdot10k
{
    public class ViewTransform
    {
        public double CenterX, CenterY;   // środek widoku w układzie terenowym (X północ, Y wschód)
        public double Scale = 1;          // piksele na metr (jedna skala dla obu osi)
        public int Width, Height;         // rozmiar kontrolki w pikselach

        // świat -> ekran. Oś Y ekranu rośnie w dół, a północ (X) ma być u góry, stąd minus.
        public float ToScreenX(double y) => (float)((y - CenterY) * Scale + Width / 2.0);
        public float ToScreenY(double x) => (float)(-(x - CenterX) * Scale + Height / 2.0);

        // ekran -> świat (odwrotność)
        public double ToWorldY(double sx) => (sx - Width / 2.0) / Scale + CenterY;
        public double ToWorldX(double sy) => -(sy - Height / 2.0) / Scale + CenterX;

        // Dopasuj widok do prostokąta (cały powiat), z małym marginesem
        public void FitTo(BBox b)
{
    CenterX = (b.MinX + b.MaxX) / 2;
    CenterY = (b.MinY + b.MaxY) / 2;
    double spanNS = Math.Max(b.MaxX - b.MinX, 1);   // zabezpieczenie przed zerem
    double spanEW = Math.Max(b.MaxY - b.MinY, 1);
    if (Width <= 0 || Height <= 0) return;           // kontrolka jeszcze bez rozmiaru
    Scale = Math.Min(Width / (spanEW * 1.05), Height / (spanNS * 1.05));
}

        // Zoom względem punktu ekranu (kursora): punkt pod kursorem zostaje w miejscu
        public void ZoomAt(float sx, float sy, double factor)
        {
            double wx = ToWorldX(sy), wy = ToWorldY(sx);   // współrzędne terenowe pod kursorem
            Scale *= factor;
            CenterY = wy - (sx - Width / 2.0) / Scale;
            CenterX = wx + (sy - Height / 2.0) / Scale;
        }

        // Przesunięcie o dx, dy pikseli
        public void Pan(float dx, float dy)
        {
            CenterY -= dx / Scale;
            CenterX += dy / Scale;
        }

        // Widoczny fragment świata jako BBox (przyda się przy indeksie)
        public BBox VisibleWorld()
        {
            double y1 = ToWorldY(0), y2 = ToWorldY(Width);
            double x1 = ToWorldX(Height), x2 = ToWorldX(0);
            return new BBox(Math.Min(x1, x2), Math.Min(y1, y2), Math.Max(x1, x2), Math.Max(y1, y2));
        }
    }
}
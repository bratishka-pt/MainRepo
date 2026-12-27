using UnityEngine;

namespace ColonyPrototype.Range
{
    internal sealed partial class DestructionRange
    {
        private static readonly string[] Tools = { "B   Постройка", "1   Пуля", "2   Снаряд", "3   Артиллерия", "4   Тяжёлый", "5   Бомба" };
        private static readonly Color Ink = new Color(.92f, .95f, .94f);
        private static readonly Color Mint = new Color(.54f, .91f, .76f);
        private static readonly Color Panel = new Color(.055f, .085f, .103f, .96f);
        private static readonly Color Muted = new Color(.70f, .77f, .79f);
        private GUIStyle label, bold;
        private static float Scale => Mathf.Min(1.3f, Screen.width / 1020f, Screen.height / 550f);

        private static void Fill(Rect area, Color tint)
        {
            GUI.color = tint;
            GUI.DrawTexture(area, Texture2D.whiteTexture);
            GUI.color = Color.white;
        }

        private void Text(Rect rect, string text, Color color, bool strong = false)
        {
            var style = strong ? bold : label;
            style.normal.textColor = color;
            GUI.Label(rect, text, style);
        }

        private bool Button(Rect rect, string text, bool active = false)
        {
            bool hover = rect.Contains(Event.current.mousePosition);
            Fill(rect, active ? Mint : hover ? new Color(.22f, .32f, .35f) : new Color(.13f, .19f, .22f));
            Text(rect, text, active ? Panel : Ink, true);
            return GUI.Button(rect, GUIContent.none, GUIStyle.none);
        }

        public void Draw()
        {
            label ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 13 };
            bold ??= new GUIStyle(label) { fontStyle = FontStyle.Bold, fontSize = 14 };
            var saved = GUI.matrix;
            float scale = Scale;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1));
            float w = Screen.width / scale, h = Screen.height / scale;
            Fill(new Rect(0, 0, w, 57), Panel);
            Fill(new Rect(0, 55, 188, 2), Mint);
            Text(new Rect(4, 0, 180, 55), "ПОЛИГОН   /   HM10", Mint, true);
            Text(new Rect(190, 0, w - 594, 55), stats, Muted);
            if (Button(new Rect(w - 393, 10, 124, 35), "Восстановить")) Reset();
            if (Button(new Rect(w - 262, 10, 114, 35), "Очистить")) Clear();
            if (Button(new Rect(w - 141, 10, 129, 35), "Esc   В меню")) exit = true;

            Fill(new Rect(0, h - 96, w, 96), Panel);
            float left = (w - 996) * .5f;
            for (int i = 0; i < Tools.Length; i++)
                if (Button(new Rect(left + i * 127, h - 84, 121, 40), Tools[i],
                    i == 0 ? building : !building && weapon == i - 1)) SetTool(i - 1);
            if (Button(new Rect(left + 764, h - 84, 232, 40),
                variant == 0 ? "Tab   Пошарпанный дом   ›" : "Tab   Обычный дом   ›")) NextModel();
            string help = building ? "ЛКМ  поставить    ·    R  повернуть    ·    Tab  сменить дом" :
                weapon == 0 ? "ЛКМ  выстрел    ·    Удерживайте для очереди" : "ЛКМ  выстрел по курсору    ·    1–5  мощность";
            Text(new Rect(0, h - 41, w, 37), help + "     /     WASD  движение   ·   ПКМ  обзор   ·   Q/E  поворот   ·   Shift/Ctrl  высота   ·   СКМ  сдвиг   ·   Колесо  зум", Muted);
            GUI.matrix = saved;
        }
    }
}

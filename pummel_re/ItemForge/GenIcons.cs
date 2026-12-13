using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Web.Script.Serialization;

class GenIcons
{
    static void Main(string[] args)
    {
        string jsonPath = args[0];
        string outDir1 = args[1];
        string outDir2 = args[2];
        Directory.CreateDirectory(outDir1);
        Directory.CreateDirectory(outDir2);

        var ser = new JavaScriptSerializer();
        var items = ser.Deserialize<List<Dictionary<string, object>>>(File.ReadAllText(jsonPath));

        int count = 0;
        foreach (var it in items)
        {
            long id = Convert.ToInt64(it["id"]);
            string kind = Convert.ToString(it["kind"]);
            string hex = it.ContainsKey("color") ? Convert.ToString(it["color"]) : "#FF4D3D";
            Color accent = ColorTranslator.FromHtml(string.IsNullOrEmpty(hex) ? "#FF4D3D" : hex);

            using (var bmp = RenderIcon(kind, accent))
            {
                string f1 = Path.Combine(outDir1, id + ".png");
                string f2 = Path.Combine(outDir2, id + ".png");
                bmp.Save(f1, ImageFormat.Png);
                bmp.Save(f2, ImageFormat.Png);
                count++;
            }
        }
        Console.WriteLine("Generated " + count + " crisp 128x128 PNG icons.");
    }

    static Bitmap RenderIcon(string kind, Color accent)
    {
        var bmp = new Bitmap(128, 128, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);

            Color ink = Color.FromArgb(255, 24, 21, 18);
            Color cream = Color.FromArgb(255, 255, 251, 242);
            Color gold = Color.FromArgb(255, 255, 190, 11);
            Color red = Color.FromArgb(255, 255, 77, 61);
            Color orange = Color.FromArgb(255, 255, 136, 17);
            Color green = Color.FromArgb(255, 22, 163, 74);
            Color sky = Color.FromArgb(255, 56, 189, 248);

            // 外底板：圆角桌游徽章（深墨描边 + 暖色底 + 彩环）
            using (var bgPath = RoundedRect(8, 8, 112, 112, 26))
            using (var accentBrush = new SolidBrush(accent))
            using (var inkPen = new Pen(ink, 6f))
            {
                g.FillPath(accentBrush, bgPath);
                g.DrawPath(inkPen, bgPath);
            }
            using (var innerPath = RoundedRect(16, 16, 96, 96, 20))
            using (var creamBrush = new SolidBrush(cream))
            using (var thinInk = new Pen(ink, 3.5f))
            {
                g.FillPath(creamBrush, innerPath);
                g.DrawPath(thinInk, innerPath);
            }

            using (var inkPen = new Pen(ink, 4.5f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var accentBrush = new SolidBrush(accent))
            using (var goldBrush = new SolidBrush(gold))
            using (var redBrush = new SolidBrush(red))
            using (var orangeBrush = new SolidBrush(orange))
            using (var greenBrush = new SolidBrush(green))
            using (var skyBrush = new SolidBrush(sky))
            using (var whiteBrush = new SolidBrush(Color.White))
            using (var darkBrush = new SolidBrush(Color.FromArgb(255, 42, 39, 36)))
            {
                switch (kind)
                {
                    case "chicken_curse":
                        // 红鸡冠
                        g.FillEllipse(redBrush, 46, 24, 16, 18); g.DrawEllipse(inkPen, 46, 24, 16, 18);
                        g.FillEllipse(redBrush, 58, 20, 18, 22); g.DrawEllipse(inkPen, 58, 20, 18, 22);
                        g.FillEllipse(redBrush, 72, 26, 15, 16); g.DrawEllipse(inkPen, 72, 26, 15, 16);
                        // 胖鸡身
                        g.FillEllipse(whiteBrush, 30, 38, 62, 58); g.DrawEllipse(inkPen, 30, 38, 62, 58);
                        // 翅膀
                        g.FillEllipse(goldBrush, 34, 62, 26, 20); g.DrawEllipse(inkPen, 34, 62, 26, 20);
                        // 尖嘴
                        PointF[] beak = { new PointF(88, 52), new PointF(108, 60), new PointF(88, 68) };
                        g.FillPolygon(orangeBrush, beak); g.DrawPolygon(inkPen, beak);
                        // 眼睛 + 红肉垂
                        g.FillEllipse(darkBrush, 74, 52, 8, 8);
                        g.FillEllipse(redBrush, 82, 68, 10, 12); g.DrawEllipse(inkPen, 82, 68, 10, 12);
                        // 爪子
                        using (var pOrange = new Pen(orange, 5f))
                        {
                            g.DrawLine(pOrange, 52, 95, 52, 106);
                            g.DrawLine(pOrange, 68, 95, 68, 106);
                        }
                        break;

                    case "sky_drop":
                    case "rocket_boots":
                    case "warp_goal":
                        // 火焰
                        PointF[] flame = { new PointF(44, 86), new PointF(28, 104), new PointF(56, 94) };
                        g.FillPolygon(goldBrush, flame); g.DrawPolygon(inkPen, flame);
                        // 火箭机身（斜45度）
                        PointF[] body = { new PointF(92, 26), new PointF(96, 56), new PointF(58, 94), new PointF(34, 70), new PointF(72, 32) };
                        g.FillPolygon(whiteBrush, body); g.DrawPolygon(inkPen, body);
                        PointF[] nose = { new PointF(92, 26), new PointF(96, 54), new PointF(74, 32) };
                        g.FillPolygon(accentBrush, nose); g.DrawPolygon(inkPen, nose);
                        // 舷窗
                        g.FillEllipse(skyBrush, 56, 52, 18, 18); g.DrawEllipse(inkPen, 56, 52, 18, 18);
                        break;

                    case "flatten_pancake":
                        // 向下箭头 + 压扁笑脸大饼
                        using (var pArrow = new Pen(red, 7f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        {
                            g.DrawLine(pArrow, 64, 24, 64, 52);
                            g.DrawLine(pArrow, 50, 40, 64, 54);
                            g.DrawLine(pArrow, 78, 40, 64, 54);
                        }
                        g.FillEllipse(goldBrush, 24, 68, 80, 28); g.DrawEllipse(inkPen, 24, 68, 80, 28);
                        g.FillEllipse(darkBrush, 46, 76, 7, 7);
                        g.FillEllipse(darkBrush, 75, 76, 7, 7);
                        g.DrawArc(inkPen, 54, 78, 20, 10, 15, 150);
                        break;

                    case "iron_ball":
                        // 铁链 + 黑铅球
                        using (var pChain = new Pen(Color.Gray, 7f))
                        {
                            g.DrawLine(pChain, 32, 36, 56, 58);
                        }
                        g.FillEllipse(darkBrush, 42, 46, 56, 56); g.DrawEllipse(inkPen, 42, 46, 56, 56);
                        g.FillEllipse(whiteBrush, 54, 56, 12, 12);
                        break;

                    case "shrink_ant":
                        using (var pinkBrush = new SolidBrush(Color.FromArgb(255, 252, 231, 243)))
                        using (var pAccent = new Pen(accent, 6f))
                        {
                            g.FillEllipse(pinkBrush, 28, 28, 72, 72);
                            g.DrawEllipse(inkPen, 28, 28, 72, 72);
                            g.DrawLine(pAccent, 34, 34, 54, 54);
                            g.DrawLine(pAccent, 94, 94, 74, 74);
                            g.DrawLine(pAccent, 94, 34, 74, 54);
                            g.DrawLine(pAccent, 34, 94, 54, 74);
                        }
                        g.FillEllipse(darkBrush, 56, 56, 16, 16);
                        break;

                    case "giant_inflate":
                        g.DrawLine(inkPen, 64, 84, 64, 104);
                        g.FillEllipse(accentBrush, 30, 22, 68, 66); g.DrawEllipse(inkPen, 30, 22, 68, 66);
                        g.FillEllipse(whiteBrush, 44, 34, 14, 18);
                        break;

                    case "hot_potato_bomb":
                    case "nuke":
                        g.DrawArc(inkPen, 68, 22, 24, 24, 180, 120);
                        g.FillEllipse(goldBrush, 84, 20, 18, 18); g.DrawEllipse(inkPen, 84, 20, 18, 18);
                        using (var grayBrush = new SolidBrush(Color.Gray))
                        {
                            g.FillRectangle(grayBrush, 52, 34, 24, 14);
                        }
                        g.DrawRectangle(inkPen, 52, 34, 24, 14);
                        g.FillEllipse(darkBrush, 30, 44, 64, 60); g.DrawEllipse(inkPen, 30, 44, 64, 60);
                        g.FillEllipse(accentBrush, 50, 62, 24, 24); g.DrawEllipse(inkPen, 50, 62, 24, 24);
                        break;

                    case "meteor_slam":
                    case "burn_gold":
                        PointF[] tail = { new PointF(46, 36), new PointF(102, 24), new PointF(90, 80) };
                        g.FillPolygon(goldBrush, tail); g.DrawPolygon(inkPen, tail);
                        g.FillEllipse(redBrush, 26, 48, 56, 56); g.DrawEllipse(inkPen, 26, 48, 56, 56);
                        g.FillEllipse(goldBrush, 40, 62, 16, 16);
                        break;

                    case "cactus":
                    case "cactus_party":
                        g.FillRectangle(greenBrush, 52, 30, 24, 64); g.DrawRectangle(inkPen, 52, 30, 24, 64);
                        g.FillRectangle(greenBrush, 30, 48, 22, 16); g.DrawRectangle(inkPen, 30, 48, 22, 16);
                        g.FillRectangle(greenBrush, 30, 38, 14, 26); g.DrawRectangle(inkPen, 30, 38, 14, 26);
                        g.FillRectangle(greenBrush, 76, 44, 22, 16); g.DrawRectangle(inkPen, 76, 44, 22, 16);
                        g.FillRectangle(greenBrush, 84, 34, 14, 26); g.DrawRectangle(inkPen, 84, 34, 14, 26);
                        g.FillRectangle(orangeBrush, 42, 86, 44, 16); g.DrawRectangle(inkPen, 42, 86, 44, 16);
                        g.FillEllipse(darkBrush, 58, 44, 5, 5); g.FillEllipse(darkBrush, 67, 44, 5, 5);
                        break;

                    case "cursed_present":
                    case "mystery_gift":
                        g.FillRectangle(accentBrush, 30, 50, 68, 50); g.DrawRectangle(inkPen, 30, 50, 68, 50);
                        g.FillRectangle(goldBrush, 24, 38, 80, 16); g.DrawRectangle(inkPen, 24, 38, 80, 16);
                        g.FillRectangle(whiteBrush, 56, 38, 16, 62); g.DrawRectangle(inkPen, 56, 38, 16, 62);
                        g.FillEllipse(goldBrush, 40, 24, 24, 16); g.DrawEllipse(inkPen, 40, 24, 24, 16);
                        g.FillEllipse(goldBrush, 64, 24, 24, 16); g.DrawEllipse(inkPen, 64, 24, 24, 16);
                        break;

                    case "ghost_cloak":
                        g.FillEllipse(whiteBrush, 34, 26, 60, 58);
                        g.FillRectangle(whiteBrush, 34, 54, 60, 44);
                        g.DrawArc(inkPen, 34, 26, 60, 58, 180, 180);
                        g.DrawLine(inkPen, 34, 55, 34, 98);
                        g.DrawLine(inkPen, 94, 55, 94, 98);
                        g.DrawLine(inkPen, 34, 98, 94, 98);
                        g.FillEllipse(darkBrush, 48, 50, 10, 10);
                        g.FillEllipse(darkBrush, 70, 50, 10, 10);
                        g.FillEllipse(redBrush, 58, 66, 12, 10);
                        break;

                    case "arc_yeet":
                    case "ragdoll_launch":
                        // 拳击手套
                        g.FillEllipse(accentBrush, 32, 26, 66, 56); g.DrawEllipse(inkPen, 32, 26, 66, 56);
                        g.FillEllipse(accentBrush, 24, 52, 28, 24); g.DrawEllipse(inkPen, 24, 52, 28, 24);
                        g.FillRectangle(goldBrush, 42, 78, 46, 22); g.DrawRectangle(inkPen, 42, 78, 46, 22);
                        break;

                    case "boing_bounce":
                        g.FillRectangle(accentBrush, 32, 24, 64, 16); g.DrawRectangle(inkPen, 32, 24, 64, 16);
                        g.DrawLine(inkPen, 40, 40, 88, 54);
                        g.DrawLine(inkPen, 88, 54, 40, 68);
                        g.DrawLine(inkPen, 40, 68, 88, 82);
                        g.FillRectangle(goldBrush, 32, 84, 64, 16); g.DrawRectangle(inkPen, 32, 84, 64, 16);
                        break;

                    case "black_hole":
                    case "tornado_spin":
                    case "teleport":
                    case "chaos_swap":
                    case "swap":
                    case "banish_start":
                        g.FillEllipse(accentBrush, 24, 24, 80, 80); g.DrawEllipse(inkPen, 24, 24, 80, 80);
                        using (var pSwirlW = new Pen(Color.White, 7f) { StartCap = LineCap.Round })
                        using (var pSwirlG = new Pen(gold, 6f) { StartCap = LineCap.Round })
                        {
                            g.DrawArc(pSwirlW, 36, 36, 56, 56, 0, 250);
                            g.DrawArc(pSwirlG, 48, 48, 32, 32, 140, 230);
                        }
                        g.FillEllipse(darkBrush, 56, 56, 16, 16);
                        break;

                    case "russian_roulette":
                    case "gamble_gold":
                        g.FillEllipse(goldBrush, 24, 24, 80, 80); g.DrawEllipse(inkPen, 24, 24, 80, 80);
                        for (int k = 0; k < 6; k++)
                        {
                            double a = k * Math.PI / 3.0;
                            float cx = 64 + (float)(Math.Cos(a) * 23) - 7;
                            float cy = 64 + (float)(Math.Sin(a) * 23) - 7;
                            g.FillEllipse(k == 0 ? redBrush : whiteBrush, cx, cy, 14, 14);
                            g.DrawEllipse(inkPen, cx, cy, 14, 14);
                        }
                        g.FillEllipse(darkBrush, 57, 57, 14, 14);
                        break;

                    case "execute":
                    case "bounty_mark":
                        g.FillEllipse(whiteBrush, 32, 24, 64, 58); g.DrawEllipse(inkPen, 32, 24, 64, 58);
                        g.FillRectangle(whiteBrush, 44, 72, 40, 26); g.DrawRectangle(inkPen, 44, 72, 40, 26);
                        g.FillEllipse(redBrush, 44, 46, 14, 14); g.DrawEllipse(inkPen, 44, 46, 14, 14);
                        g.FillEllipse(redBrush, 70, 46, 14, 14); g.DrawEllipse(inkPen, 70, 46, 14, 14);
                        g.DrawLine(inkPen, 56, 82, 56, 98); g.DrawLine(inkPen, 72, 82, 72, 98);
                        break;

                    case "smite":
                        PointF[] bolt = { new PointF(70, 20), new PointF(34, 68), new PointF(62, 68), new PointF(52, 108), new PointF(94, 56), new PointF(66, 56) };
                        g.FillPolygon(goldBrush, bolt); g.DrawPolygon(inkPen, bolt);
                        break;

                    case "trophy":
                    case "trophy_steal":
                        PointF[] crown = { new PointF(28, 86), new PointF(24, 42), new PointF(46, 58), new PointF(64, 30), new PointF(82, 58), new PointF(104, 42), new PointF(100, 86) };
                        g.FillPolygon(goldBrush, crown); g.DrawPolygon(inkPen, crown);
                        g.FillRectangle(accentBrush, 28, 86, 72, 16); g.DrawRectangle(inkPen, 28, 86, 72, 16);
                        break;

                    case "rob_item":
                    case "steal":
                    case "drain":
                        // 磁铁
                        using (var pMag = new Pen(accent, 18f))
                        using (var lightGrayBrush = new SolidBrush(Color.LightGray))
                        {
                            g.DrawArc(pMag, 36, 36, 56, 56, 0, 180);
                            g.FillRectangle(accentBrush, 27, 30, 18, 36);
                            g.FillRectangle(accentBrush, 83, 30, 18, 36);
                            g.FillRectangle(lightGrayBrush, 27, 26, 18, 14); g.DrawRectangle(inkPen, 27, 26, 18, 14);
                            g.FillRectangle(lightGrayBrush, 83, 26, 18, 14); g.DrawRectangle(inkPen, 83, 26, 18, 14);
                        }
                        break;

                    case "robin_hood":
                    case "tax_redistribute":
                        g.DrawLine(inkPen, 64, 26, 64, 98);
                        g.DrawLine(inkPen, 38, 98, 90, 98);
                        g.DrawLine(inkPen, 28, 44, 100, 44);
                        PointF[] pL = { new PointF(34, 44), new PointF(22, 72), new PointF(46, 72) };
                        PointF[] pR = { new PointF(94, 44), new PointF(82, 72), new PointF(106, 72) };
                        g.FillPolygon(goldBrush, pL); g.DrawPolygon(inkPen, pL);
                        g.FillPolygon(goldBrush, pR); g.DrawPolygon(inkPen, pR);
                        break;

                    case "mass_skip":
                    case "skip":
                        using (var iceBrush = new SolidBrush(Color.FromArgb(255, 219, 234, 254)))
                        using (var pAccent = new Pen(accent, 6f))
                        {
                            g.FillEllipse(iceBrush, 26, 26, 76, 76);
                            g.DrawEllipse(inkPen, 26, 26, 76, 76);
                            g.DrawLine(pAccent, 64, 32, 64, 96);
                            g.DrawLine(pAccent, 32, 64, 96, 64);
                            g.DrawLine(pAccent, 42, 42, 86, 86);
                            g.DrawLine(pAccent, 86, 42, 42, 86);
                        }
                        break;

                    case "mass_mute":
                    case "mute":
                        g.FillEllipse(whiteBrush, 26, 26, 76, 76); g.DrawEllipse(inkPen, 26, 26, 76, 76);
                        using (var pMute = new Pen(red, 10f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        {
                            g.DrawLine(pMute, 40, 40, 88, 88);
                            g.DrawLine(pMute, 88, 40, 40, 88);
                        }
                        break;

                    case "shield":
                    case "thorns_armor":
                    case "heal":
                    case "full_heal":
                    case "cleanse":
                        PointF[] sh = { new PointF(64, 22), new PointF(98, 36), new PointF(94, 72), new PointF(64, 104), new PointF(34, 72), new PointF(30, 36) };
                        g.FillPolygon(accentBrush, sh); g.DrawPolygon(inkPen, sh);
                        g.FillRectangle(whiteBrush, 58, 44, 12, 36);
                        g.FillRectangle(whiteBrush, 46, 56, 36, 12);
                        break;

                    case "soul_link":
                        using (var p1 = new Pen(accent, 11f))
                        using (var p2 = new Pen(red, 11f))
                        {
                            g.DrawEllipse(p1, 24, 46, 44, 34);
                            g.DrawEllipse(p2, 60, 46, 44, 34);
                            g.DrawEllipse(inkPen, 24, 46, 44, 34);
                            g.DrawEllipse(inkPen, 60, 46, 44, 34);
                        }
                        break;

                    case "hp_swap":
                        g.FillEllipse(redBrush, 28, 30, 36, 34); g.DrawEllipse(inkPen, 28, 30, 36, 34);
                        g.FillEllipse(greenBrush, 64, 62, 36, 34); g.DrawEllipse(inkPen, 64, 62, 36, 34);
                        using (var pSwap = new Pen(gold, 7f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        {
                            g.DrawLine(pSwap, 42, 82, 86, 44);
                        }
                        break;

                    case "scapegoat_doll":
                        g.FillEllipse(goldBrush, 46, 26, 36, 36); g.DrawEllipse(inkPen, 46, 26, 36, 36);
                        g.FillRectangle(orangeBrush, 26, 62, 76, 14); g.DrawRectangle(inkPen, 26, 62, 76, 14);
                        g.FillRectangle(goldBrush, 54, 62, 20, 40); g.DrawRectangle(inkPen, 54, 62, 20, 40);
                        g.FillEllipse(darkBrush, 55, 38, 6, 6);
                        g.FillEllipse(darkBrush, 68, 38, 6, 6);
                        break;

                    case "board_mine":
                        g.FillEllipse(darkBrush, 22, 62, 84, 36); g.DrawEllipse(inkPen, 22, 62, 84, 36);
                        g.FillEllipse(redBrush, 48, 46, 32, 30); g.DrawEllipse(inkPen, 48, 46, 32, 30);
                        using (var pGold = new Pen(gold, 6f))
                        {
                            g.DrawLine(pGold, 64, 20, 64, 38);
                            g.DrawLine(pGold, 36, 30, 48, 42);
                            g.DrawLine(pGold, 92, 30, 80, 42);
                        }
                        break;

                    case "hitchhike_leash":
                        using (var pLeash = new Pen(accent, 9f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        {
                            g.DrawBezier(pLeash, 30, 92, 54, 88, 66, 38, 92, 36);
                        }
                        g.FillEllipse(goldBrush, 20, 78, 26, 26); g.DrawEllipse(inkPen, 20, 78, 26, 26);
                        g.FillEllipse(accentBrush, 78, 22, 28, 28); g.DrawEllipse(inkPen, 78, 22, 28, 28);
                        break;

                    case "bag_shuffle":
                        g.FillRectangle(accentBrush, 24, 44, 36, 46); g.DrawRectangle(inkPen, 24, 44, 36, 46);
                        g.FillRectangle(goldBrush, 68, 44, 36, 46); g.DrawRectangle(inkPen, 68, 44, 36, 46);
                        using (var pInkThick = new Pen(ink, 6f))
                        {
                            g.DrawArc(pInkThick, 34, 22, 60, 26, 180, 180);
                            g.DrawArc(pInkThick, 34, 82, 60, 24, 0, 180);
                        }
                        break;

                    case "item_clone":
                        g.FillRectangle(whiteBrush, 26, 26, 48, 58); g.DrawRectangle(inkPen, 26, 26, 48, 58);
                        g.FillRectangle(accentBrush, 52, 42, 48, 58); g.DrawRectangle(inkPen, 52, 42, 48, 58);
                        g.FillRectangle(whiteBrush, 70, 58, 12, 26);
                        g.FillRectangle(whiteBrush, 63, 65, 26, 12);
                        break;

                    case "extreme_dice":
                        g.FillRectangle(whiteBrush, 26, 26, 76, 76); g.DrawRectangle(inkPen, 26, 26, 76, 76);
                        g.FillEllipse(redBrush, 38, 38, 16, 16); g.DrawEllipse(inkPen, 38, 38, 16, 16);
                        g.FillEllipse(skyBrush, 74, 74, 16, 16); g.DrawEllipse(inkPen, 74, 74, 16, 16);
                        g.FillEllipse(darkBrush, 74, 38, 14, 14);
                        g.FillEllipse(darkBrush, 38, 74, 14, 14);
                        g.FillEllipse(orangeBrush, 56, 56, 16, 16);
                        break;

                    case "key_rain":
                        g.FillEllipse(skyBrush, 28, 28, 44, 34); g.DrawEllipse(inkPen, 28, 28, 44, 34);
                        g.FillEllipse(skyBrush, 54, 22, 46, 40); g.DrawEllipse(inkPen, 54, 22, 46, 40);
                        g.FillEllipse(goldBrush, 34, 78, 18, 18); g.DrawEllipse(inkPen, 34, 78, 18, 18);
                        g.FillEllipse(goldBrush, 56, 86, 18, 18); g.DrawEllipse(inkPen, 56, 86, 18, 18);
                        g.FillEllipse(goldBrush, 78, 78, 18, 18); g.DrawEllipse(inkPen, 78, 78, 18, 18);
                        break;

                    case "key_parasite":
                        g.FillEllipse(accentBrush, 28, 34, 68, 48); g.DrawEllipse(inkPen, 28, 34, 68, 48);
                        g.FillEllipse(goldBrush, 70, 44, 16, 16); g.DrawEllipse(inkPen, 70, 44, 16, 16);
                        g.FillEllipse(goldBrush, 36, 82, 22, 22); g.DrawEllipse(inkPen, 36, 82, 22, 22);
                        break;

                    case "chaos_roulette":
                        g.FillEllipse(accentBrush, 24, 24, 80, 80); g.DrawEllipse(inkPen, 24, 24, 80, 80);
                        using (var pGold = new Pen(gold, 7f))
                        using (var pSky = new Pen(sky, 7f))
                        using (var pGreen = new Pen(green, 7f))
                        {
                            g.DrawLine(pGold, 64, 24, 64, 64);
                            g.DrawLine(pSky, 64, 64, 98, 84);
                            g.DrawLine(pGreen, 64, 64, 30, 84);
                        }
                        g.FillEllipse(whiteBrush, 50, 50, 28, 28); g.DrawEllipse(inkPen, 50, 50, 28, 28);
                        break;

                    case "spell_reflect":
                        PointF[] shield = { new PointF(64, 22), new PointF(98, 36), new PointF(92, 76), new PointF(64, 104), new PointF(36, 76), new PointF(30, 36) };
                        g.FillPolygon(skyBrush, shield); g.DrawPolygon(inkPen, shield);
                        using (var pWhite = new Pen(Color.White, 6f))
                        using (var pGoldArc = new Pen(gold, 5.5f))
                        {
                            g.DrawLine(pWhite, 46, 52, 64, 38);
                            g.DrawLine(pWhite, 50, 74, 82, 48);
                            g.DrawArc(pGoldArc, 44, 48, 40, 40, 210, 220);
                        }
                        break;

                    case "exact_dice":
                        g.FillRectangle(whiteBrush, 26, 28, 76, 72); g.DrawRectangle(inkPen, 26, 28, 76, 72);
                        g.FillRectangle(accentBrush, 36, 38, 56, 20); g.DrawRectangle(inkPen, 36, 38, 56, 20);
                        g.FillEllipse(goldBrush, 38, 68, 16, 16); g.DrawEllipse(inkPen, 38, 68, 16, 16);
                        g.FillEllipse(skyBrush, 58, 68, 16, 16); g.DrawEllipse(inkPen, 58, 68, 16, 16);
                        g.FillEllipse(redBrush, 78, 68, 16, 16); g.DrawEllipse(inkPen, 78, 68, 16, 16);
                        break;

                    case "trojan_item":
                        g.FillRectangle(accentBrush, 28, 44, 72, 54); g.DrawRectangle(inkPen, 28, 44, 72, 54);
                        g.FillRectangle(goldBrush, 56, 44, 16, 54); g.DrawRectangle(inkPen, 56, 44, 16, 54);
                        g.FillEllipse(darkBrush, 46, 22, 36, 30); g.DrawEllipse(inkPen, 46, 22, 36, 30);
                        g.FillEllipse(whiteBrush, 54, 30, 8, 8);
                        g.FillEllipse(whiteBrush, 68, 30, 8, 8);
                        break;

                    case "toll_gate":
                        g.FillRectangle(goldBrush, 24, 36, 16, 66); g.DrawRectangle(inkPen, 24, 36, 16, 66);
                        g.FillRectangle(goldBrush, 88, 36, 16, 66); g.DrawRectangle(inkPen, 88, 36, 16, 66);
                        g.FillRectangle(redBrush, 20, 52, 88, 18); g.DrawRectangle(inkPen, 20, 52, 88, 18);
                        g.FillEllipse(goldBrush, 50, 22, 28, 28); g.DrawEllipse(inkPen, 50, 22, 28, 28);
                        break;

                    case "move_goal":
                        g.FillRectangle(goldBrush, 30, 50, 68, 44); g.DrawRectangle(inkPen, 30, 50, 68, 44);
                        g.FillRectangle(orangeBrush, 26, 38, 76, 18); g.DrawRectangle(inkPen, 26, 38, 76, 18);
                        g.FillEllipse(skyBrush, 56, 52, 16, 18); g.DrawEllipse(inkPen, 56, 52, 16, 18);
                        using (var pSkyArc = new Pen(sky, 6f))
                        {
                            g.DrawArc(pSkyArc, 20, 20, 88, 36, 195, 150);
                        }
                        break;

                    case "extra_turn":
                        g.FillEllipse(goldBrush, 26, 26, 76, 76); g.DrawEllipse(inkPen, 26, 26, 76, 76);
                        g.FillEllipse(whiteBrush, 38, 38, 52, 52); g.DrawEllipse(inkPen, 38, 38, 52, 52);
                        using (var pHandInk = new Pen(ink, 6f))
                        using (var pHandRed = new Pen(red, 5.5f))
                        {
                            g.DrawLine(pHandInk, 64, 64, 64, 44);
                            g.DrawLine(pHandRed, 64, 64, 80, 64);
                        }
                        g.FillEllipse(accentBrush, 80, 74, 24, 24); g.DrawEllipse(inkPen, 80, 74, 24, 24);
                        break;

                    case "minigame_wager":
                        g.FillRectangle(whiteBrush, 24, 30, 44, 64); g.DrawRectangle(inkPen, 24, 30, 44, 64);
                        g.FillRectangle(accentBrush, 60, 38, 44, 64); g.DrawRectangle(inkPen, 60, 38, 44, 64);
                        g.FillEllipse(goldBrush, 48, 50, 32, 32); g.DrawEllipse(inkPen, 48, 50, 32, 32);
                        break;

                    case "reverse_move":
                        PointF[] revArrow = { new PointF(26, 64), new PointF(64, 30), new PointF(64, 48), new PointF(100, 48), new PointF(100, 80), new PointF(64, 80), new PointF(64, 98) };
                        g.FillPolygon(accentBrush, revArrow); g.DrawPolygon(inkPen, revArrow);
                        g.FillEllipse(goldBrush, 76, 56, 16, 16); g.DrawEllipse(inkPen, 76, 56, 16, 16);
                        break;

                    case "snipe":
                        g.FillEllipse(whiteBrush, 26, 26, 76, 76); g.DrawEllipse(inkPen, 26, 26, 76, 76);
                        g.DrawEllipse(inkPen, 42, 42, 44, 44);
                        using (var pCross = new Pen(red, 5f))
                        {
                            g.DrawLine(pCross, 64, 22, 64, 106);
                            g.DrawLine(pCross, 22, 64, 106, 64);
                        }
                        g.FillEllipse(redBrush, 58, 58, 12, 12);
                        break;

                    case "vampire":
                    case "blood_pact":
                        {
                            PointF[] drop = { new PointF(64, 22), new PointF(92, 66), new PointF(64, 104), new PointF(36, 66) };
                            g.FillPolygon(redBrush, drop); g.DrawPolygon(inkPen, drop);
                            g.FillEllipse(goldBrush, 52, 64, 24, 24); g.DrawEllipse(inkPen, 52, 64, 24, 24);
                        }
                        break;

                    case "gold":
                        g.FillEllipse(goldBrush, 26, 26, 76, 76); g.DrawEllipse(inkPen, 26, 26, 76, 76);
                        g.FillEllipse(whiteBrush, 42, 42, 44, 44); g.DrawEllipse(inkPen, 42, 42, 44, 44);
                        g.FillEllipse(goldBrush, 54, 54, 20, 20); g.DrawEllipse(inkPen, 54, 54, 20, 20);
                        break;

                    default:
                        PointF[] star = new PointF[10];
                        for (int i = 0; i < 10; i++)
                        {
                            double r = (i % 2 == 0) ? 38 : 18;
                            double a = -Math.PI / 2 + i * Math.PI / 5;
                            star[i] = new PointF(64 + (float)(Math.Cos(a) * r), 64 + (float)(Math.Sin(a) * r));
                        }
                        g.FillPolygon(goldBrush, star); g.DrawPolygon(inkPen, star);
                        break;
                }
            }
        }
        return bmp;
    }

    static GraphicsPath RoundedRect(float x, float y, float w, float h, float r)
    {
        var p = new GraphicsPath();
        float d = r * 2;
        p.AddArc(x, y, d, d, 180, 90);
        p.AddArc(x + w - d, y, d, d, 270, 90);
        p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        p.AddArc(x, y + h - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}

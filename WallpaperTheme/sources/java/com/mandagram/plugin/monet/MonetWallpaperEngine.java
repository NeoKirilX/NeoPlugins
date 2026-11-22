package com.mandagram.plugin.monet;

import java.io.File;
import java.awt.image.BufferedImage;
import java.awt.Graphics2D;
import javax.imageio.ImageIO;
import javax.swing.SwingUtilities;
import java.lang.reflect.Field;
import java.lang.reflect.Method;
import java.util.Map;
import java.util.List;
import java.util.concurrent.atomic.AtomicBoolean;
import sun.misc.Unsafe;

public class MonetWallpaperEngine implements Runnable {
    private static final int ACTION_THEME = 1;
    private static final int ACTION_PICKER = 2;
    private static volatile int sCurrentAction = ACTION_THEME;
    private static volatile String sPickerInitialHex = "";
    private static volatile Object sPendingScheme = null;
    private static volatile Object sCustomScheme = null;
    private static volatile long sPendingPacked = 0L;
    private static volatile Boolean sPendingIsDark = null;
    private static final MonetWallpaperEngine sInstance = new MonetWallpaperEngine();
    private static final AtomicBoolean sPickerOpen = new AtomicBoolean(false);
    private static volatile String sPickedColorHex = null;
    private static Unsafe sUnsafe = null;

    static {
        try {
            Field f = Unsafe.class.getDeclaredField("theUnsafe");
            f.setAccessible(true);
            sUnsafe = (Unsafe) f.get(null);
        } catch (Throwable t) {
            t.printStackTrace();
        }
    }

    public static Object getActiveCustomScheme() {
        return sCustomScheme;
    }

    public static int parseColorHex(String hex) {
        if (hex == null || hex.isEmpty()) return 0;
        String s = hex.trim();
        if (s.startsWith("#")) s = s.substring(1);
        try {
            long val = Long.parseLong(s, 16);
            if (s.length() <= 6) {
                return (int) (0xFF000000L | val);
            }
            return (int) val;
        } catch (Throwable t) {
            return 0;
        }
    }

    public static void openColorPickerDialog(final String currentHex) {
        if (sPickerOpen.compareAndSet(false, true)) {
            sPickerInitialHex = (currentHex != null) ? currentHex : "";
            sCurrentAction = ACTION_PICKER;
            if (SwingUtilities.isEventDispatchThread()) {
                sInstance.run();
            } else {
                SwingUtilities.invokeLater(sInstance);
            }
        }
    }

    public static String getPickedColorHex() {
        String res = sPickedColorHex;
        sPickedColorHex = null;
        return res;
    }

    public static int extractSeedColor(String filePath) {
        try {
            if (filePath == null || filePath.isEmpty()) return 0;
            File f = new File(filePath);
            if (!f.exists() || !f.isFile()) return 0;
            BufferedImage img = ImageIO.read(f);
            if (img == null) return 0;
            int targetW = 64;
            int targetH = 64;
            BufferedImage scaled = new BufferedImage(targetW, targetH, BufferedImage.TYPE_INT_ARGB);
            Graphics2D g = scaled.createGraphics();
            g.drawImage(img, 0, 0, targetW, targetH, null);
            g.dispose();
            int[] pixels = ((java.awt.image.DataBufferInt) scaled.getRaster().getDataBuffer()).getData();

            ClassLoader cl = MonetWallpaperEngine.class.getClassLoader();
            Class<?> clsCelebi = Class.forName("com.materialkolor.quantize.QuantizerCelebi", true, cl);
            Object celebiInst = clsCelebi.getField("INSTANCE").get(null);
            Method mQuantize = clsCelebi.getMethod("quantize", int[].class, int.class);
            Map<?, ?> map = (Map<?, ?>) mQuantize.invoke(celebiInst, pixels, 128);

            Class<?> clsScore = Class.forName("com.materialkolor.score.Score", true, cl);
            Object scoreInst = clsScore.getField("INSTANCE").get(null);
            Method mScore = clsScore.getMethod("score", Map.class, int.class, Integer.class, boolean.class);
            List<?> list = (List<?>) mScore.invoke(scoreInst, map, 4, Integer.valueOf(0xFF904A32), true);

            if (list != null && !list.isEmpty()) {
                return ((Number) list.get(0)).intValue();
            }
        } catch (Throwable t) {
            t.printStackTrace();
        }
        return 0;
    }

    public static int normalizeSeedColor(int rawArgb, boolean chromaBoost) {
        return normalizeSeedColor(rawArgb, chromaBoost, 55.0);
    }

    public static int normalizeSeedColor(int rawArgb, boolean chromaBoost, double minTargetChroma) {
        if (!chromaBoost) return rawArgb;
        try {
            ClassLoader cl = MonetWallpaperEngine.class.getClassLoader();
            Class<?> clsHct = Class.forName("com.materialkolor.hct.Hct", true, cl);
            Object companion = clsHct.getField("Companion").get(null);
            Method mFromInt = companion.getClass().getMethod("fromInt", int.class);
            Object hct = mFromInt.invoke(companion, rawArgb);

            Method mGetHue = clsHct.getMethod("getHue");
            Method mGetChroma = clsHct.getMethod("getChroma");
            double hue = (Double) mGetHue.invoke(hct);
            double chroma = (Double) mGetChroma.invoke(hct);

            double targetChroma = Math.max(chroma, minTargetChroma);
            double targetTone = 52.0;

            Method mFrom = companion.getClass().getMethod("from", double.class, double.class, double.class);
            Object normHct = mFrom.invoke(companion, hue, targetChroma, targetTone);
            Method mToInt = clsHct.getMethod("toInt");
            return (Integer) mToInt.invoke(normHct);
        } catch (Throwable t) {
            return rawArgb;
        }
    }

    private static long adjustColorTone(long packedColor, double deltaTone) {
        int argb = (int) (packedColor >>> 32);
        try {
            ClassLoader cl = MonetWallpaperEngine.class.getClassLoader();
            Class<?> clsHct = Class.forName("com.materialkolor.hct.Hct", true, cl);
            Object companion = clsHct.getField("Companion").get(null);
            Method mFromInt = companion.getClass().getMethod("fromInt", int.class);
            Object hct = mFromInt.invoke(companion, argb);

            Method mGetHue = clsHct.getMethod("getHue");
            Method mGetChroma = clsHct.getMethod("getChroma");
            Method mGetTone = clsHct.getMethod("getTone");
            double hue = (Double) mGetHue.invoke(hct);
            double chroma = (Double) mGetChroma.invoke(hct);
            double tone = (Double) mGetTone.invoke(hct);

            double targetTone = Math.max(0.0, Math.min(100.0, tone + deltaTone));
            Method mFrom = companion.getClass().getMethod("from", double.class, double.class, double.class);
            Object adjHct = mFrom.invoke(companion, hue, chroma, targetTone);
            Method mToInt = clsHct.getMethod("toInt");
            int newArgb = (Integer) mToInt.invoke(adjHct);
            return ((long) (newArgb & 0xFFFFFFFFL)) << 32;
        } catch (Throwable t) {
            return packedColor;
        }
    }

    private static void updateSchemeField(Object scheme, String fieldName, double deltaTone) {
        if (sUnsafe == null || scheme == null) return;
        try {
            Field f = scheme.getClass().getDeclaredField(fieldName);
            long offset = sUnsafe.objectFieldOffset(f);
            long oldVal = sUnsafe.getLong(scheme, offset);
            long newVal = adjustColorTone(oldVal, deltaTone);
            sUnsafe.putLong(scheme, offset, newVal);
        } catch (Throwable ignored) {
        }
    }

    private static void enhanceColorSchemeContrast(Object scheme, boolean isDark, boolean isAmoled, double contrastLevel) {
        if (scheme == null || Math.abs(contrastLevel) < 0.001) return;
        double c = Math.max(-1.0, Math.min(1.0, contrastLevel));
        if (isDark) {
            updateSchemeField(scheme, "surfaceContainer", c * 22.0);
            updateSchemeField(scheme, "surfaceContainerLow", c * 18.0);
            updateSchemeField(scheme, "surfaceContainerLowest", c * 14.0);
            updateSchemeField(scheme, "surfaceContainerHigh", c * 26.0);
            updateSchemeField(scheme, "surfaceContainerHighest", c * 30.0);
            updateSchemeField(scheme, "surfaceVariant", c * 24.0);
            updateSchemeField(scheme, "outline", c * 25.0);
            updateSchemeField(scheme, "outlineVariant", c * 28.0);
            updateSchemeField(scheme, "onSurface", c * 10.0);
            updateSchemeField(scheme, "onSurfaceVariant", c * 16.0);
            if (!isAmoled) {
                updateSchemeField(scheme, "surface", -c * 5.0);
                updateSchemeField(scheme, "background", -c * 5.0);
                updateSchemeField(scheme, "surfaceDim", -c * 5.0);
            }
        } else {
            updateSchemeField(scheme, "surfaceContainer", -c * 16.0);
            updateSchemeField(scheme, "surfaceContainerLow", -c * 12.0);
            updateSchemeField(scheme, "surfaceContainerHigh", -c * 20.0);
            updateSchemeField(scheme, "surfaceContainerHighest", -c * 24.0);
            updateSchemeField(scheme, "surfaceVariant", -c * 18.0);
            updateSchemeField(scheme, "outline", -c * 25.0);
            updateSchemeField(scheme, "outlineVariant", -c * 22.0);
            updateSchemeField(scheme, "onSurface", -c * 12.0);
            updateSchemeField(scheme, "onSurfaceVariant", -c * 16.0);
        }
    }

    public static Object buildColorScheme(long seedColor, boolean isDark, boolean isAmoled, String styleName, double contrastLevel, boolean isExtendedFidelity) {
        try {
            ClassLoader cl = MonetWallpaperEngine.class.getClassLoader();
            Class<?> clsPaletteStyle = Class.forName("com.materialkolor.PaletteStyle", true, cl);
            Object styleObj = clsPaletteStyle.getField("TonalSpot").get(null);

            if (styleName != null) {
                String s = styleName.toLowerCase().replace("_", "").replace("-", "");
                if ("vibrant".equals(s)) {
                    styleObj = clsPaletteStyle.getField("Vibrant").get(null);
                } else if ("fidelity".equals(s)) {
                    styleObj = clsPaletteStyle.getField("Fidelity").get(null);
                } else if ("neutral".equals(s)) {
                    styleObj = clsPaletteStyle.getField("Neutral").get(null);
                } else if ("expressive".equals(s)) {
                    styleObj = clsPaletteStyle.getField("Expressive").get(null);
                } else if ("content".equals(s)) {
                    styleObj = clsPaletteStyle.getField("Content").get(null);
                } else if ("rainbow".equals(s)) {
                    styleObj = clsPaletteStyle.getField("Rainbow").get(null);
                } else if ("fruitsalad".equals(s)) {
                    styleObj = clsPaletteStyle.getField("FruitSalad").get(null);
                } else if ("monochrome".equals(s)) {
                    styleObj = clsPaletteStyle.getField("Monochrome").get(null);
                }
            }

            Class<?> clsDyn = Class.forName("com.materialkolor.DynamicColorSchemeKt", true, cl);
            Class<?> clsColor = Class.forName("androidx.compose.ui.graphics.Color", true, cl);
            Class<?> clsFunc1 = Class.forName("kotlin.jvm.functions.Function1", true, cl);

            Method mDyn = clsDyn.getMethod("dynamicColorScheme-mm0v_cE$default",
                long.class, boolean.class, boolean.class,
                clsColor, clsColor, clsColor, clsColor, clsColor, clsColor,
                clsPaletteStyle, double.class, boolean.class,
                clsFunc1,
                int.class, Object.class
            );

            Object scheme = mDyn.invoke(null,
                seedColor,
                isDark,
                isAmoled,
                null, null, null, null, null, null,
                styleObj,
                contrastLevel,
                isExtendedFidelity,
                null,
                4088,
                null
            );

            enhanceColorSchemeContrast(scheme, isDark, isAmoled, contrastLevel);
            return scheme;
        } catch (Throwable t) {
            t.printStackTrace();
            return null;
        }
    }

    public void run() {
        int act = sCurrentAction;
        if (act == ACTION_PICKER) {
            try {
                int curColor = parseColorHex(sPickerInitialHex);
                java.awt.Color initial = (curColor != 0) ? new java.awt.Color(curColor, false) : new java.awt.Color(0x2A, 0x82, 0xE4);
                java.awt.Color chosen = javax.swing.JColorChooser.showDialog(null, "Material 3 Monet Accent Color", initial);
                if (chosen != null) {
                    sPickedColorHex = String.format("#%02X%02X%02X", chosen.getRed(), chosen.getGreen(), chosen.getBlue());
                }
            } catch (Throwable t) {
                t.printStackTrace();
            } finally {
                sPickerOpen.set(false);
                sCurrentAction = ACTION_THEME;
            }
            return;
        }

        try {
            Object scheme = sPendingScheme;
            long packed = sPendingPacked;
            Boolean explicitDark = sPendingIsDark;
            if (scheme == null) return;
            sCustomScheme = scheme;

            ClassLoader cl = MonetWallpaperEngine.class.getClassLoader();
            Class<?> clsThemeKt = Class.forName("com.mandagram.ui.theme.ThemeKt", true, cl);
            Field fScheme = clsThemeKt.getDeclaredField("ExteraMonetEveningRedDarkScheme");

            Object base = sUnsafe.staticFieldBase(fScheme);
            long offset = sUnsafe.staticFieldOffset(fScheme);
            sUnsafe.putObject(base, offset, scheme);

            try {
                Field fSchemePis = clsThemeKt.getDeclaredField("ExteraMonetPistachioDarkScheme");
                Object basePis = sUnsafe.staticFieldBase(fSchemePis);
                long offsetPis = sUnsafe.staticFieldOffset(fSchemePis);
                sUnsafe.putObject(basePis, offsetPis, scheme);
            } catch (Throwable ignored) {
            }

            Class<?> clsTheme = Class.forName("com.mandagram.ui.theme.ThemeManager", true, cl);
            Object themeInst = clsTheme.getField("INSTANCE").get(null);

            if (explicitDark != null) {
                try {
                    Method mSetDark = clsTheme.getMethod("setDark", boolean.class);
                    mSetDark.invoke(themeInst, explicitDark.booleanValue());
                } catch (Throwable ignored) {
                }
            }

            Class<?> clsMonetSeed = Class.forName("com.mandagram.ui.theme.MonetSeed", true, cl);
            Object seedEveningRed = clsMonetSeed.getField("EVENING_RED").get(null);
            Object seedPistachio = clsMonetSeed.getField("PISTACHIO").get(null);
            Method mSetSeed = clsTheme.getMethod("setSeed", clsMonetSeed);
            Method mGetSeedColor = clsTheme.getMethod("getSeedColor-0d7_KjU");
            Method mGetColor = clsMonetSeed.getMethod("getColor-0d7_KjU");

            long curColor = ((Long) mGetSeedColor.invoke(themeInst)).longValue();
            long colorEve = ((Long) mGetColor.invoke(seedEveningRed)).longValue();

            Object targetSeed = (curColor == colorEve) ? seedPistachio : seedEveningRed;
            mSetSeed.invoke(themeInst, targetSeed);

            try {
                Class<?> clsSnapshot = Class.forName("androidx.compose.runtime.snapshots.Snapshot", true, cl);
                Object comp = clsSnapshot.getField("Companion").get(null);
                Method mSend = comp.getClass().getMethod("sendApplyNotifications");
                mSend.invoke(comp);
            } catch (Throwable ignored) {
            }

            try {
                for (java.awt.Window w : java.awt.Window.getWindows()) {
                    w.repaint();
                }
            } catch (Throwable ignored) {
            }
        } catch (Throwable t) {
            t.printStackTrace();
        }
    }

    public static boolean applyCustomScheme(Object scheme, long packed, Boolean explicitDark) {
        if (scheme == null) return false;
        sPendingScheme = scheme;
        sPendingPacked = packed;
        sPendingIsDark = explicitDark;
        sCurrentAction = ACTION_THEME;
        if (SwingUtilities.isEventDispatchThread()) {
            sInstance.run();
        } else {
            SwingUtilities.invokeLater(sInstance);
        }
        return true;
    }

    public static boolean applyCustomScheme(Object scheme, long packed) {
        return applyCustomScheme(scheme, packed, null);
    }

    public static int resolveColorFromSource(String colorSource, String customColorHex, String filePath) {
        if ("preset_blue".equals(colorSource)) return 0xFF2A82E4;
        if ("preset_purple".equals(colorSource)) return 0xFF6750A4;
        if ("preset_green".equals(colorSource)) return 0xFF006C51;
        if ("preset_red".equals(colorSource)) return 0xFFB3261E;
        if ("preset_orange".equals(colorSource)) return 0xFFE65100;
        if ("preset_amber".equals(colorSource)) return 0xFFC67D00;
        if ("preset_pink".equals(colorSource)) return 0xFFD81B60;
        if ("preset_teal".equals(colorSource)) return 0xFF00838F;
        if ("preset_mint".equals(colorSource)) return 0xFF2E7D32;
        if ("preset_lavender".equals(colorSource)) return 0xFF7E57C2;

        if ("custom_color".equals(colorSource) || "custom".equals(colorSource) || "picker".equals(colorSource)) {
            int c = parseColorHex(customColorHex);
            if (c != 0) return c;
        }

        if (filePath != null && !filePath.isEmpty() && !"custom_color".equals(filePath)) {
            int c = extractSeedColor(filePath);
            if (c != 0) return c;
        }

        int c = parseColorHex(customColorHex);
        if (c != 0) return c;
        return 0xFF2A82E4;
    }

    public static int updateTheme(String filePath, String styleName, boolean isAmoled, boolean chromaBoost) {
        return updateThemeFull(filePath, styleName, isAmoled, chromaBoost, 55.0, 0.0, false, "auto", "wallpaper", false, "");
    }

    public static int updateThemeFull(
        String filePath,
        String styleName,
        boolean isAmoled,
        boolean chromaBoost,
        double targetChroma,
        double contrastLevel,
        boolean isExtendedFidelity,
        String themeMode,
        String colorSource,
        boolean customColorOverride,
        String customColorHex
    ) {
        int rawColor = 0;
        if (customColorOverride && (colorSource == null || "wallpaper".equals(colorSource))) {
            rawColor = parseColorHex(customColorHex);
        }
        if (rawColor == 0) {
            rawColor = resolveColorFromSource(colorSource, customColorHex, filePath);
        }
        if (rawColor == 0) return 0;

        int normColor = normalizeSeedColor(rawColor, chromaBoost, targetChroma);
        long packed = ((long) (normColor & 0xFFFFFFFFL)) << 32;

        ClassLoader cl = MonetWallpaperEngine.class.getClassLoader();
        try {
            Class<?> clsTheme = Class.forName("com.mandagram.ui.theme.ThemeManager", true, cl);
            Object themeInst = clsTheme.getField("INSTANCE").get(null);

            boolean isDark = true;
            Boolean explicitDark = null;
            if ("dark".equalsIgnoreCase(themeMode)) {
                isDark = true;
                explicitDark = Boolean.TRUE;
            } else if ("light".equalsIgnoreCase(themeMode)) {
                isDark = false;
                explicitDark = Boolean.FALSE;
            } else {
                Method mIsDark = clsTheme.getMethod("isDark");
                isDark = (Boolean) mIsDark.invoke(themeInst);
            }

            Object scheme = buildColorScheme(packed, isDark, isAmoled, styleName, contrastLevel, isExtendedFidelity);
            if (scheme != null) {
                applyCustomScheme(scheme, packed, explicitDark);
            }
        } catch (Throwable t) {
            t.printStackTrace();
        }
        return normColor;
    }
}

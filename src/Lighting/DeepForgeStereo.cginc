// Force the retained single-pass variant only while ATT renders an SPI camera.
#if defined(DEEP_FORGE_STEREO) && !defined(STEREO_INSTANCING_ON)
    #define STEREO_INSTANCING_ON 1
#endif
#include "UnityCG.cginc"

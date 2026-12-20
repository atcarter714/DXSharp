#include <windows.h>
#include <x3daudio.h>
#include <cstddef>
#include <cmath>
#include <cstdio>

static_assert(sizeof(X3DAUDIO_HANDLE)==20);
static_assert(sizeof(X3DAUDIO_VECTOR)==12);
static_assert(sizeof(X3DAUDIO_CONE)==32);
static_assert(sizeof(X3DAUDIO_DISTANCE_CURVE_POINT)==8);
static_assert(sizeof(X3DAUDIO_DISTANCE_CURVE)==12);
static_assert(sizeof(X3DAUDIO_LISTENER)==56);
static_assert(sizeof(X3DAUDIO_EMITTER)==128);
static_assert(sizeof(X3DAUDIO_DSP_SETTINGS)==56);
static_assert(offsetof(X3DAUDIO_LISTENER,pCone)==48);
static_assert(offsetof(X3DAUDIO_EMITTER,pChannelAzimuths)==72);
static_assert(offsetof(X3DAUDIO_EMITTER,CurveDistanceScaler)==120);
static_assert(offsetof(X3DAUDIO_DSP_SETTINGS,DopplerFactor)==36);

int main() {
    X3DAUDIO_HANDLE handle{};
    if(FAILED(X3DAudioInitialize(SPEAKER_STEREO,343.5f,handle))) return 1;
    X3DAUDIO_LISTENER listener{};
    listener.OrientFront.z=1; listener.OrientTop.y=1;
    X3DAUDIO_EMITTER emitter{};
    emitter.OrientFront.z=1; emitter.OrientTop.y=1;
    emitter.Position.x=-4; emitter.Position.z=4;
    emitter.ChannelCount=1; emitter.CurveDistanceScaler=1; emitter.DopplerScaler=1;
    float matrix[2]{};
    X3DAUDIO_DSP_SETTINGS settings{};
    settings.pMatrixCoefficients=matrix; settings.SrcChannelCount=1; settings.DstChannelCount=2;
    X3DAudioCalculate(handle,&listener,&emitter,X3DAUDIO_CALCULATE_MATRIX|X3DAUDIO_CALCULATE_DOPPLER,&settings);
    if(!(matrix[0]>matrix[1]) || std::abs(settings.DopplerFactor-1)>1e-4f) return 2;
    std::printf("X3DAudio SDK header ABI and native stereo result: %f %f, doppler %f\n",matrix[0],matrix[1],settings.DopplerFactor);
    return 0;
}

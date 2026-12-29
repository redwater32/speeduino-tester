/*
  TESTER SPEEDUINO - Arduino Mega 2560
  ====================================
  Generuje sygnal walu i walkow, napiecia czujnikow, VSS, flex fuel i styki.
  Sterowanie: program TesterSpeeduino.exe na PC, monitor portu szeregowego 115200
  (komenda "help") i/lub potencjometry.

  Podlaczenie do Speeduino v0.4.4b. "IDC" to numer pinu 40-pinowego zlacza plytki.

  WYJSCIA CYFROWE (kazde przez szeregowy rezystor 220 ohm)
  pin testera   sygnal                         Speeduino v0.4.4b
     11         wal (trigger 1)                IDC 25 (Mega 19)
     12         walek 1 (trigger 2)            IDC 24 (Mega 18)
     13         walek 2 / VVT2 (trigger 3)     J2 pin 1 (Mega 3)
      5         VSS, predkosc pojazdu          J5 pin 4 (Mega 20)
      2         flex fuel, typ GM              IDC 14 (Mega 2)
     22         sprzeglo / launch (do masy)    IDC 18 (Mega 51)
     23         klimatyzacja (do masy)         wg TunerStudio
     24         N2O (do masy)                  wg TunerStudio
     25         zapas (do masy)                wg TunerStudio
     GND        masa                           IDC 9, 10, 12 lub 23

  WYJSCIA ANALOGOWE (PWM, kazde MUSI miec filtr RC: 1 kohm szeregowo + 10 uF do masy)
      6         TPS                            IDC 22 (A2)
      7         MAP                            IDC 11 (A3)  ! patrz uwaga nizej
      8         AFR / lambda 1                 IDC 21 (A8)
     46         CLT, temp. cieczy              IDC 19 (A1)  za filtrem wtornik
     45         IAT, temp. powietrza           IDC 20 (A0)  za filtrem wtornik
     44         cisnienie paliwa               wg TunerStudio, np. J5 pin 2 (A10)
      9         cisnienie oleju                wg TunerStudio, np. J5 pin 1 (A9)
     10         AFR / lambda 2                 wg TunerStudio

  MAP: wyjscie czujnika MPX4250 na plytce (U5, noga 1) jest na tym samym obwodzie co
  IDC 11. Nie podlaczaj wyjscia MAP testera, dopoki czujnik jest wlutowany.
  Albo odlacz jego noge 1, albo zostaw czujnik i zadawaj cisnienie wezykiem.

  Zworki: JP2 i JP3 = Hall, JP4 i JP5 = Off (tester sam wystawia 0/5 V).

  CLT i IAT: Speeduino ma na tych wejsciach rezystor 2,49 kohm do +5 V, wiec za
  filtrem RC potrzebny jest wtornik na wzmacniaczu rail-to-rail (np. MCP6002, 5 V).
  Bez wtornika: filtr 220 ohm + 47 uF i komenda "rntc 245" (220 + ok. 25 ohm pinu).
  Program skompensuje wtedy podciaganie, ale najwyzsza temperatura to ok. 88 C.

  POTENCJOMETRY (opcja, 10 kohm miedzy 5 V i GND, suwak do pinu), wlacza "pot <kanal> 1":
  A0 rpm, A1 tps, A2 map, A3 clt, A4 iat, A5 afr, A6 afr2, A7 fuel, A8 oil,
  A9 vss, A10 eth, A11 ftemp, A12 cam1, A13 cam2

  WAZNE: polacz masy obu plytek. Do wyjsc testera nie podlaczaj niczego, co ma wiecej niz 5 V.
  Przy obrotach > 0 Speeduino uruchamia cewki, wtryskiwacze i pompe. Na aucie odlacz je.
*/

#include <EEPROM.h>
#include <avr/pgmspace.h>
#include <util/atomic.h>

#if !defined(__AVR_ATmega2560__)
#error "Wybierz plytke Arduino Mega 2560 (procesor ATmega2560)"
#endif

// ======================= KONFIGURACJA (zgodnie z TunerStudio) =======================

// Komendy wykonywane po wlaczeniu, rozdzielone srednikiem, np. "rpm 900;clt 85"
#ifndef KOMENDY_STARTOWE
#define KOMENDY_STARTOWE ""
#endif

struct NtcPoint {
  float tempC;
  float ohm;
};

// Czujniki GM, czyli domyslna kalibracja Speeduino. Inny czujnik = inne 3 punkty.
const NtcPoint CLT_POINTS[3] = {{-40.0, 100700.0}, {30.0, 2238.0}, {99.0, 177.0}};
const NtcPoint IAT_POINTS[3] = {{-40.0, 100700.0}, {30.0, 2238.0}, {99.0, 177.0}};
const float NTC_BIAS_OHM = 2490.0;    // rezystor podciagajacy na plytce Speeduino

const float MAP_KPA_AT_0V = 10.0;     // MPX4250A
const float MAP_KPA_AT_5V = 260.0;
const float AFR_AT_0V = 7.35;         // Innovate LC-1 / LC-2 Default
const float AFR_AT_5V = 22.39;
const float TPS_V_CLOSED = 0.5;       // napiecie przy 0 %
const float TPS_V_OPEN = 4.5;         // napiecie przy 100 %
const float PRESSURE_BAR_MAX = 10.0;  // czujniki cisnienia: 0,5 V = 0 bar, 4,5 V = max
const float VSS_PULSES_PER_KM = 3000.0;

// ======================= PINY =======================

const uint8_t PIN_CRANK = 11;   // OC1A
const uint8_t PIN_CAM1 = 12;    // OC1B
const uint8_t PIN_CAM2 = 13;    // OC1C (takze LED na plytce)
const uint8_t PIN_VSS = 5;      // OC3A
const uint8_t PIN_FLEX = 2;     // OC3B
const uint8_t PIN_TPS = 6;      // OC4A
const uint8_t PIN_MAP = 7;      // OC4B
const uint8_t PIN_AFR = 8;      // OC4C
const uint8_t PIN_CLT = 46;     // OC5A
const uint8_t PIN_IAT = 45;     // OC5B
const uint8_t PIN_FUEL = 44;    // OC5C
const uint8_t PIN_OIL = 9;      // OC2B
const uint8_t PIN_AFR2 = 10;    // OC2A

const uint8_t SWITCH_COUNT = 4;
const uint8_t SWITCH_PINS[SWITCH_COUNT] = {22, 23, 24, 25};
const char *const SWITCH_NAMES[SWITCH_COUNT] = {"sprzeglo", "klima", "n2o", "zapas"};

// ======================= KANALY =======================

enum ChannelId : uint8_t {
  CH_RPM, CH_TPS, CH_MAP, CH_CLT, CH_IAT, CH_AFR, CH_AFR2, CH_FUEL, CH_OIL,
  CH_VSS, CH_ETH, CH_FTEMP, CH_CAM1, CH_CAM2,
  CH_COUNT
};

struct ChannelInfo {
  const char *name;
  const char *unit;
  float minValue;
  float maxValue;
  float defaultValue;
};

const ChannelInfo CHANNELS[CH_COUNT] = {
  {"rpm",   "obr/min",       0.0, 12000.0,   0.0},
  {"tps",   "%",             0.0,   100.0,   0.0},
  {"map",   "kPa",          10.0,   260.0, 100.0},
  {"clt",   "C",           -40.0,   140.0,  20.0},
  {"iat",   "C",           -40.0,   140.0,  20.0},
  {"afr",   "AFR",          7.35,   22.39,  14.7},
  {"afr2",  "AFR",          7.35,   22.39,  14.7},
  {"fuel",  "bar",           0.0,    10.0,   3.0},
  {"oil",   "bar",           0.0,    10.0,   3.0},
  {"vss",   "km/h",          0.0,   300.0,   0.0},
  {"eth",   "% etanolu",     0.0,   130.0,   5.0},   // od 120: blad czujnika
  {"ftemp", "C (paliwo)",  -40.0,   125.0,  20.0},
  {"cam1",  "st. walu",    -60.0,    60.0,   0.0},
  {"cam2",  "st. walu",    -60.0,    60.0,   0.0},
};

enum CamType : uint8_t { CAM_NONE, CAM_SINGLE, CAM_4_1, CAM_HALF_MOON, CAM_TYPE_COUNT };
const char *const CAM_NAMES[CAM_TYPE_COUNT] = {
  "brak", "1 zab (Single tooth)", "4-1", "polksiezyc (Poll level)"
};

struct WheelConfig {
  uint8_t teeth;       // zeby lacznie z brakujacymi
  uint8_t missing;
  uint8_t camType;
  uint8_t onCam;       // 1 = kolo glowne kreci sie z predkoscia walka
  uint8_t inverted;
};

struct Settings {
  uint32_t magic;
  float values[CH_COUNT];
  WheelConfig wheel;
  float testerVcc;     // zmierzone 5 V testera
  float ecuVcc;        // zmierzone 5 V Speeduino
  float ntcSeriesOhm;  // 0 = za filtrem CLT/IAT jest wtornik
  uint16_t potMask;
  uint16_t checksum;
};

struct Sweep {
  bool active;
  float from;
  float to;
  uint32_t startMs;
  uint32_t halfPeriodMs;
};

struct DemoPoint {
  uint8_t second;
  uint16_t rpm;
  uint8_t tps;
  uint8_t mapKpa;
  uint8_t afrTenths;
  uint8_t vss;
  uint8_t clt;
};

// Rozruch, wolne obroty, przyspieszanie, hamowanie silnikiem, zgaszenie.
const DemoPoint DEMO[] PROGMEM = {
  { 0,    0,  0, 100, 147,   0, 20},
  { 1,    0,  0, 100, 147,   0, 20},
  { 2,  200,  0,  95, 147,   0, 20},
  { 4,  220,  0,  90, 130,   0, 20},
  { 5, 1400,  0,  45, 130,   0, 22},
  { 8, 1100,  0,  38, 135,   0, 30},
  {15,  850,  0,  35, 147,   0, 60},
  {18, 2500, 25,  70, 140,  15, 65},
  {24, 6000, 90,  98, 126,  60, 75},
  {25, 3800, 90,  97, 126,  62, 76},
  {32, 6500, 95,  98, 125, 110, 85},
  {33, 6300,  0,  25, 200, 110, 86},
  {42, 2000,  0,  22, 200,  45, 88},
  {48,  900,  0,  35, 147,   0, 90},
  {54,  850,  0,  35, 147,   0, 90},
  {55,    0,  0, 100, 147,   0, 90},
  {60,    0,  0, 100, 147,   0, 90},
};
const uint8_t DEMO_COUNT = sizeof(DEMO) / sizeof(DEMO[0]);

const uint32_t SETTINGS_MAGIC = 0x53545431UL;
Settings settings;
float voltageOverride[CH_COUNT];   // < 0 = wylaczone
bool outputClipped[CH_COUNT];
float potFiltered[CH_COUNT];
Sweep sweeps[CH_COUNT];
bool demoActive = false;
uint32_t demoStartMs = 0;
uint8_t switchMask = 0;

// ======================= SYGNAL WALU I WALKOW (Timer1) =======================
// Zbocza przelacza sprzetowo komparator Timer1, przerwanie tylko przygotowuje
// nastepny stan. Dlatego opoznienie przerwan nie wnosi drgan fazy sygnalu.

const uint8_t BIT_CRANK = _BV(COM1A0);
const uint8_t BIT_CAM1 = _BV(COM1B0);
const uint8_t BIT_CAM2 = _BV(COM1C0);
const uint8_t COM_BASE = _BV(COM1A1) | _BV(COM1B1) | _BV(COM1C1);

const uint16_t MAX_STEPS = 1024;
const uint16_t TARGET_STEPS = 600;   // na cykl 720 stopni
const float MIN_STEP_US = 20.0;      // zapas czasu na obsluge przerwania
const float MIN_RPM = 20.0;

uint8_t patterns[2][MAX_STEPS];
uint8_t activePatternIndex = 0;
uint16_t stepsPerTooth = 4;
bool camDirty = false;
bool engineRunning = false;
float actualRpm = 0.0;

const uint8_t *volatile isrPattern = patterns[0];
const uint8_t *volatile isrNextPattern = patterns[0];
volatile bool isrSwapPending = false;
volatile uint16_t isrSteps = 4;
volatile uint16_t isrIndex = 0;
volatile uint8_t isrInvertMask = 0;
volatile uint8_t isrPreviousState = 0;
volatile uint8_t isrTeethToDrop = 0;
volatile bool isrDropping = false;
volatile bool isrRatePending = false;
volatile uint16_t isrNextTop = 0;
volatile uint8_t isrNextClock = 0;
volatile uint8_t isrClock = 0;

ISR(TIMER1_COMPA_vect) {
  uint16_t index = isrIndex + 1;
  if (index >= isrSteps) {
    index = 0;
    if (isrSwapPending) {
      isrPattern = isrNextPattern;
      isrSwapPending = false;
    }
  }
  isrIndex = index;

  uint8_t state = isrPattern[index];
  if (!(state & BIT_CRANK)) {
    isrDropping = false;
  } else if (isrTeethToDrop && !(isrPreviousState & BIT_CRANK)) {
    isrTeethToDrop--;
    isrDropping = true;
  }
  isrPreviousState = state;
  if (isrDropping) {
    state &= ~BIT_CRANK;
  }
  TCCR1A = COM_BASE | (state ^ isrInvertMask);

  if (isrRatePending) {
    const uint16_t top = isrNextTop;
    const bool clockChanged = isrNextClock != isrClock;
    if (clockChanged) {
      isrClock = isrNextClock;
      TCCR1B = _BV(WGM12) | isrClock;
      TCNT1 = 0;
    }
    // Nowy TOP nie moze byc ponizej biezacego stanu licznika.
    if (clockChanged || TCNT1 + 48 < top) {
      OCR1A = top;
      OCR1B = top;
      OCR1C = top;
      isrRatePending = false;
    }
  }
}

uint16_t teethPerCycle() {
  return settings.wheel.onCam ? settings.wheel.teeth : settings.wheel.teeth * 2U;
}

uint16_t computeStepsPerTooth() {
  uint16_t steps = 4;
  while ((uint32_t)teethPerCycle() * (steps + 4) <= TARGET_STEPS) {
    steps += 4;
  }
  return steps;
}

// Zbocze walka nigdy nie wypada w tej samej chwili co zbocze walu.
int16_t angleToStep(float degrees, uint16_t totalSteps) {
  int16_t step = (int16_t)lround(degrees * totalSteps / 720.0);
  if (step % (int16_t)(stepsPerTooth / 2) == 0) {
    step++;
  }
  return step;
}

void addCamPulse(uint8_t *pattern, uint16_t totalSteps, float startDeg, float widthDeg, uint8_t bitMask) {
  const int16_t first = angleToStep(startDeg, totalSteps);
  int16_t last = angleToStep(startDeg + widthDeg, totalSteps);
  if (last < first + 2) {
    last = first + 2;
  }
  for (int16_t step = first; step < last; step++) {
    pattern[(step + totalSteps) % totalSteps] |= bitMask;
  }
}

void buildPattern(uint8_t *pattern) {
  const WheelConfig &wheel = settings.wheel;
  const uint16_t teeth = teethPerCycle();
  const uint16_t totalSteps = teeth * stepsPerTooth;

  // Krok 0 to narastajace zbocze zeba nr 1, czyli pierwszego po przerwie.
  uint16_t step = 0;
  for (uint16_t tooth = 0; tooth < teeth; tooth++) {
    const bool present = (tooth % wheel.teeth) < (uint16_t)(wheel.teeth - wheel.missing);
    for (uint16_t part = 0; part < stepsPerTooth; part++) {
      pattern[step++] = (present && part < stepsPerTooth / 2) ? BIT_CRANK : 0;
    }
  }

  const float cam1Shift = settings.values[CH_CAM1];
  const float cam2Shift = settings.values[CH_CAM2];
  switch (wheel.camType) {
    case CAM_SINGLE:
      addCamPulse(pattern, totalSteps, 90.0 + cam1Shift, 20.0, BIT_CAM1);
      break;
    case CAM_4_1:
      for (uint8_t tooth = 0; tooth < 3; tooth++) {
        addCamPulse(pattern, totalSteps, 90.0 + tooth * 180.0 + cam1Shift, 40.0, BIT_CAM1);
      }
      break;
    case CAM_HALF_MOON:
      addCamPulse(pattern, totalSteps, 180.0 + cam1Shift, 360.0, BIT_CAM1);
      break;
    default:
      break;
  }
  if (wheel.camType != CAM_NONE) {
    addCamPulse(pattern, totalSteps, 90.0 + cam2Shift, 20.0, BIT_CAM2);
  }
}

float maxRpmForWheel() {
  const float stepsPerRev = teethPerCycle() * stepsPerTooth / 2.0;
  return 60.0e6 / (stepsPerRev * MIN_STEP_US);
}

void setRpm(float rpm) {
  if (rpm < MIN_RPM) {
    ATOMIC_BLOCK(ATOMIC_RESTORESTATE) {
      TCCR1B = _BV(WGM12);
      isrRatePending = false;
    }
    engineRunning = false;
    actualRpm = 0.0;
    return;
  }

  rpm = min(rpm, maxRpmForWheel());
  const float cyclesPerStep = F_CPU * 120.0 / (rpm * teethPerCycle() * stepsPerTooth);
  uint8_t clockBits = _BV(CS10);
  uint8_t prescaler = 1;
  if (cyclesPerStep > 65000.0) {
    clockBits = _BV(CS11);
    prescaler = 8;
  }
  const uint16_t top = (uint16_t)lround(cyclesPerStep / prescaler) - 1;
  actualRpm = F_CPU * 120.0 / ((top + 1.0) * prescaler * teethPerCycle() * stepsPerTooth);

  ATOMIC_BLOCK(ATOMIC_RESTORESTATE) {
    if (engineRunning) {
      isrNextTop = top;
      isrNextClock = clockBits;
      isrRatePending = true;
    } else {
      OCR1A = top;
      OCR1B = top;
      OCR1C = top;
      TCNT1 = 0;
      isrClock = clockBits;
      isrRatePending = false;
      TCCR1B = _BV(WGM12) | clockBits;
    }
  }
  engineRunning = true;
}

// Zmiana kola: generator staje na chwile, wiec Speeduino traci synchronizacje.
void applyWheel() {
  setRpm(0.0);
  stepsPerTooth = computeStepsPerTooth();
  buildPattern(patterns[0]);
  ATOMIC_BLOCK(ATOMIC_RESTORESTATE) {
    activePatternIndex = 0;
    isrPattern = patterns[0];
    isrSwapPending = false;
    isrSteps = teethPerCycle() * stepsPerTooth;
    isrIndex = 0;
    isrPreviousState = 0;
    isrTeethToDrop = 0;
    isrDropping = false;
    isrInvertMask = settings.wheel.inverted ? (BIT_CRANK | BIT_CAM1 | BIT_CAM2) : 0;
  }
  camDirty = false;
  setRpm(settings.values[CH_RPM]);
}

// Przesuniecie walkow (VVT) bez przerywania sygnalu: podmiana wzoru na poczatku cyklu.
void updateCamPattern() {
  if (!camDirty || isrSwapPending) {
    return;
  }
  const uint8_t target = 1 - activePatternIndex;
  buildPattern(patterns[target]);
  ATOMIC_BLOCK(ATOMIC_RESTORESTATE) {
    if (engineRunning) {
      isrNextPattern = patterns[target];
      isrSwapPending = true;
    } else {
      isrPattern = patterns[target];
    }
  }
  activePatternIndex = target;
  camDirty = false;
}

// ======================= VSS I FLEX (Timer3, tik 4 us) =======================

const float TIMER3_HZ = F_CPU / 64.0;
volatile uint16_t vssHalfPeriod = 0;
volatile uint16_t flexLowTicks = 0;
volatile uint16_t flexHighTicks = 0;
volatile bool flexRisingNext = true;

ISR(TIMER3_COMPA_vect) {
  OCR3A += vssHalfPeriod;
}

ISR(TIMER3_COMPB_vect) {
  if (flexRisingNext) {
    OCR3B += flexHighTicks;
    TCCR3A = (TCCR3A & ~_BV(COM3B0)) | _BV(COM3B1);
    flexRisingNext = false;
  } else {
    OCR3B += flexLowTicks;
    TCCR3A |= _BV(COM3B1) | _BV(COM3B0);
    flexRisingNext = true;
  }
}

void setVss(float kmh) {
  const float frequency = kmh * VSS_PULSES_PER_KM / 3600.0;
  const float halfPeriod = frequency > 0.0 ? TIMER3_HZ / (2.0 * frequency) : 1.0e9;
  ATOMIC_BLOCK(ATOMIC_RESTORESTATE) {
    if (halfPeriod > 65000.0) {
      TIMSK3 &= ~_BV(OCIE3A);
      TCCR3A &= ~(_BV(COM3A1) | _BV(COM3A0));
    } else {
      vssHalfPeriod = (uint16_t)max(halfPeriod, 50.0f);
      if (!(TIMSK3 & _BV(OCIE3A))) {
        OCR3A = TCNT3 + vssHalfPeriod;
        TIFR3 = _BV(OCF3A);
        TCCR3A |= _BV(COM3A0);
        TIMSK3 |= _BV(OCIE3A);
      }
    }
  }
}

// Czujnik GM: 50 Hz = 0 %, 150 Hz = 100 % etanolu.
// Czas stanu niskiego = temperatura paliwa: 1 ms = -40 C, 5 ms = 125 C.
void setFlex(float ethanolPct, float fuelTempC) {
  const float period = TIMER3_HZ / (50.0 + ethanolPct);
  const float lowTime = (fuelTempC + 81.25) / 41.25 * (TIMER3_HZ / 1000.0);
  ATOMIC_BLOCK(ATOMIC_RESTORESTATE) {
    flexLowTicks = (uint16_t)lround(lowTime);
    flexHighTicks = (uint16_t)lround(period - lowTime);
  }
}

// ======================= WYJSCIA ANALOGOWE (PWM) =======================

// Rezystancja termistora z rownania Steinharta-Harta wyznaczonego przez 3 punkty.
float ntcResistance(const NtcPoint *points, float tempC) {
  float logR[3];
  float inverseT[3];
  for (uint8_t i = 0; i < 3; i++) {
    logR[i] = log(points[i].ohm);
    inverseT[i] = 1.0 / (points[i].tempC + 273.15);
  }
  const float slope2 = (inverseT[1] - inverseT[0]) / (logR[1] - logR[0]);
  const float slope3 = (inverseT[2] - inverseT[0]) / (logR[2] - logR[0]);
  const float c = (slope3 - slope2) / (logR[2] - logR[1]) / (logR[0] + logR[1] + logR[2]);
  const float b = slope2 - c * (logR[0] * logR[0] + logR[0] * logR[1] + logR[1] * logR[1]);
  const float a = inverseT[0] - logR[0] * (b + c * logR[0] * logR[0]);

  const float target = 1.0 / (tempC + 273.15);
  float x = logR[1];
  for (uint8_t i = 0; i < 12; i++) {
    x -= (a + x * (b + c * x * x) - target) / (b + 3.0 * c * x * x);
  }
  return exp(x);
}

bool isAnalog(uint8_t channel) {
  return channel >= CH_TPS && channel <= CH_OIL;
}

// Napiecie na wejsciu Speeduino, w skali jego wlasnego zasilania 5 V.
float channelVoltage(uint8_t channel) {
  const float value = settings.values[channel];
  float ratio = 0.0;
  float resistance;
  switch (channel) {
    case CH_TPS:
      ratio = (TPS_V_CLOSED + (TPS_V_OPEN - TPS_V_CLOSED) * value / 100.0) / 5.0;
      break;
    case CH_MAP:
      ratio = (value - MAP_KPA_AT_0V) / (MAP_KPA_AT_5V - MAP_KPA_AT_0V);
      break;
    case CH_AFR:
    case CH_AFR2:
      ratio = (value - AFR_AT_0V) / (AFR_AT_5V - AFR_AT_0V);
      break;
    case CH_FUEL:
    case CH_OIL:
      ratio = 0.1 + 0.8 * value / PRESSURE_BAR_MAX;
      break;
    case CH_CLT:
    case CH_IAT:
      resistance = ntcResistance(channel == CH_CLT ? CLT_POINTS : IAT_POINTS, value);
      ratio = resistance / (resistance + NTC_BIAS_OHM);
      break;
    default:
      break;
  }
  return ratio * settings.ecuVcc;
}

void writeAnalog(uint8_t channel) {
  float volts = voltageOverride[channel] >= 0.0 ? voltageOverride[channel] : channelVoltage(channel);

  // Bez wtornika rezystor filtra tworzy dzielnik z podciaganiem w Speeduino.
  if (channel == CH_CLT || channel == CH_IAT) {
    const float loading = settings.ntcSeriesOhm / NTC_BIAS_OHM;
    volts = volts * (1.0 + loading) - settings.ecuVcc * loading;
  }

  float duty = volts / settings.testerVcc;
  outputClipped[channel] = duty < -0.002 || duty > 1.002;
  duty = constrain(duty, 0.0, 1.0);
  const uint16_t duty10 = (uint16_t)constrain(lround(duty * 1024.0) - 1, 0L, 1023L);
  const uint8_t duty8 = (uint8_t)constrain(lround(duty * 256.0) - 1, 0L, 255L);

  switch (channel) {
    case CH_TPS:  OCR4A = duty10; break;
    case CH_MAP:  OCR4B = duty10; break;
    case CH_AFR:  OCR4C = duty10; break;
    case CH_CLT:  OCR5A = duty10; break;
    case CH_IAT:  OCR5B = duty10; break;
    case CH_FUEL: OCR5C = duty10; break;
    case CH_OIL:  OCR2B = duty8; break;
    case CH_AFR2: OCR2A = duty8; break;
    default: break;
  }
}

// ======================= OBSLUGA KANALOW =======================

void applyChannel(uint8_t channel) {
  switch (channel) {
    case CH_RPM:
      setRpm(settings.values[CH_RPM]);
      break;
    case CH_VSS:
      setVss(settings.values[CH_VSS]);
      break;
    case CH_ETH:
    case CH_FTEMP:
      setFlex(settings.values[CH_ETH], settings.values[CH_FTEMP]);
      break;
    case CH_CAM1:
    case CH_CAM2:
      camDirty = true;
      break;
    default:
      writeAnalog(channel);
      break;
  }
}

void setChannel(uint8_t channel, float value) {
  settings.values[channel] = constrain(value, CHANNELS[channel].minValue, CHANNELS[channel].maxValue);
  voltageOverride[channel] = -1.0;
  applyChannel(channel);
}

void applyAll() {
  for (uint8_t channel = 0; channel < CH_COUNT; channel++) {
    voltageOverride[channel] = -1.0;
    if (channel != CH_RPM) {
      applyChannel(channel);
    }
  }
  applyWheel();
}

// Reczna zmiana kanalu ma pierwszenstwo przed demo, przemiataniem i potencjometrem.
void takeManualControl(uint8_t channel) {
  demoActive = false;
  sweeps[channel].active = false;
  settings.potMask &= ~(1U << channel);
}

void updatePots() {
  for (uint8_t channel = 0; channel < CH_COUNT; channel++) {
    if (!(settings.potMask & (1U << channel))) {
      continue;
    }
    const float reading = analogRead(A0 + channel) / 1023.0;
    potFiltered[channel] += 0.2 * (reading - potFiltered[channel]);
    const ChannelInfo &info = CHANNELS[channel];
    const float range = info.maxValue - info.minValue;
    const float value = info.minValue + potFiltered[channel] * range;
    if (fabs(value - settings.values[channel]) > range * 0.002) {
      setChannel(channel, value);
    }
  }
}

void updateSweeps(uint32_t now) {
  for (uint8_t channel = 0; channel < CH_COUNT; channel++) {
    const Sweep &sweep = sweeps[channel];
    if (!sweep.active) {
      continue;
    }
    const uint32_t phase = (now - sweep.startMs) % (2 * sweep.halfPeriodMs);
    float position = (float)phase / sweep.halfPeriodMs;
    if (position > 1.0) {
      position = 2.0 - position;
    }
    setChannel(channel, sweep.from + (sweep.to - sweep.from) * position);
  }
}

float interpolate(float from, float to, float position) {
  return from + (to - from) * position;
}

void updateDemo(uint32_t now) {
  if (!demoActive) {
    return;
  }
  DemoPoint a;
  DemoPoint b;
  memcpy_P(&b, &DEMO[DEMO_COUNT - 1], sizeof(b));
  const float seconds = ((now - demoStartMs) % (b.second * 1000UL)) / 1000.0;
  uint8_t next = 1;
  memcpy_P(&b, &DEMO[next], sizeof(b));
  while (seconds >= b.second && next < DEMO_COUNT - 1) {
    next++;
    memcpy_P(&b, &DEMO[next], sizeof(b));
  }
  memcpy_P(&a, &DEMO[next - 1], sizeof(a));
  const float position = (seconds - a.second) / (b.second - a.second);
  setChannel(CH_RPM, interpolate(a.rpm, b.rpm, position));
  setChannel(CH_TPS, interpolate(a.tps, b.tps, position));
  setChannel(CH_MAP, interpolate(a.mapKpa, b.mapKpa, position));
  setChannel(CH_AFR, interpolate(a.afrTenths, b.afrTenths, position) / 10.0);
  setChannel(CH_VSS, interpolate(a.vss, b.vss, position));
  setChannel(CH_CLT, interpolate(a.clt, b.clt, position));
}

// Styk jak prawdziwy przelacznik: zwarcie do masy albo rozwarcie.
void setSwitch(uint8_t index, bool closed) {
  digitalWrite(SWITCH_PINS[index], LOW);
  pinMode(SWITCH_PINS[index], closed ? OUTPUT : INPUT);
  bitWrite(switchMask, index, closed);
}

// ======================= USTAWIENIA =======================

void loadDefaults() {
  memset(&settings, 0, sizeof(settings));
  settings.magic = SETTINGS_MAGIC;
  for (uint8_t channel = 0; channel < CH_COUNT; channel++) {
    settings.values[channel] = CHANNELS[channel].defaultValue;
  }
  settings.wheel = {36, 1, CAM_SINGLE, 0, 0};
  settings.testerVcc = 5.0;
  settings.ecuVcc = 5.0;
  settings.ntcSeriesOhm = 0.0;
}

uint16_t settingsChecksum(const Settings &data) {
  const uint8_t *bytes = (const uint8_t *)&data;
  uint16_t sum = 0xA5A5;
  for (uint16_t i = 0; i < offsetof(Settings, checksum); i++) {
    sum = (uint16_t)((sum << 1) | (sum >> 15)) ^ bytes[i];
  }
  return sum;
}

bool loadSettings() {
  Settings stored;
  EEPROM.get(0, stored);
  if (stored.magic != SETTINGS_MAGIC || stored.checksum != settingsChecksum(stored)) {
    return false;
  }
  settings = stored;
  return true;
}

void saveSettings() {
  settings.checksum = settingsChecksum(settings);
  EEPROM.put(0, settings);
}

// ======================= KOMENDY =======================

void printHelp() {
  Serial.println(F("\n--- TESTER SPEEDUINO ---"));
  Serial.println(F("<kanal> <wartosc>   np. rpm 900 | clt 85 | tps 12.5 | map 45 | vss 90"));
  for (uint8_t channel = 0; channel < CH_COUNT; channel++) {
    const ChannelInfo &info = CHANNELS[channel];
    Serial.print(F("    "));
    Serial.print(info.name);
    Serial.print(F("\t"));
    Serial.print(info.minValue);
    Serial.print(F(" .. "));
    Serial.print(info.maxValue);
    Serial.print(F(" "));
    Serial.println(info.unit);
  }
  Serial.println(F("kolo <zeby> <brakujace> [walek] [na_walku]"));
  Serial.println(F("    walek: 0 brak, 1 jeden zab, 2 = 4-1, 3 polksiezyc; na_walku: 0/1"));
  Serial.println(F("    np. kolo 60 2 1 | kolo 36 1 3 | rozdzielacz 4 cyl: kolo 2 0 0"));
  Serial.println(F("inv <0/1>           odwrocenie sygnalow walu i walkow"));
  Serial.println(F("ubytek <n>          zgub n zebow (test utraty synchronizacji)"));
  Serial.println(F("sweep <kanal> <od> <do> <sekundy>   przemiatanie tam i z powrotem"));
  Serial.println(F("sweep off           koniec przemiatania"));
  Serial.println(F("demo <0/1>          rozruch + jazda, petla 60 s"));
  Serial.println(F("v <kanal> <wolty>   napiecie wprost, np. zwarcie: v clt 0, przerwa: v clt 5"));
  Serial.println(F("sprzeglo|klima|n2o|zapas <0/1>      styk do masy"));
  Serial.println(F("pot <kanal|all> <0/1>               sterowanie potencjometrem"));
  Serial.println(F("vcc <V> / vecu <V>  zmierzone 5 V testera / 5 V Speeduino"));
  Serial.println(F("rntc <ohm>          rezystor filtra CLT/IAT bez wtornika (0 = wtornik)"));
  Serial.println(F("status | off (rpm 0) | save | load | def"));
}

void printWheel() {
  const WheelConfig &wheel = settings.wheel;
  Serial.print(F("kolo "));
  Serial.print(wheel.teeth);
  Serial.print(F("-"));
  Serial.print(wheel.missing);
  Serial.print(wheel.onCam ? F(" na walku rozrzadu") : F(" na wale"));
  Serial.print(F(", walek: "));
  Serial.print(CAM_NAMES[wheel.camType]);
  Serial.print(wheel.inverted ? F(", odwrocone") : F(""));
  Serial.print(F(", max "));
  Serial.print(maxRpmForWheel(), 0);
  Serial.println(F(" obr/min"));
}

void printStatus() {
  Serial.println();
  printWheel();
  for (uint8_t channel = 0; channel < CH_COUNT; channel++) {
    Serial.print(CHANNELS[channel].name);
    Serial.print(F("\t"));
    if (voltageOverride[channel] >= 0.0) {
      Serial.print(F("napiecie wprost"));
    } else {
      Serial.print(channel == CH_RPM ? actualRpm : settings.values[channel]);
      Serial.print(F(" "));
      Serial.print(CHANNELS[channel].unit);
    }
    if (isAnalog(channel)) {
      Serial.print(F("\t"));
      Serial.print(voltageOverride[channel] >= 0.0 ? voltageOverride[channel] : channelVoltage(channel), 3);
      Serial.print(F(" V"));
      if (outputClipped[channel]) {
        Serial.print(F("  ! poza zakresem wyjscia"));
      }
    }
    if (settings.potMask & (1U << channel)) {
      Serial.print(F("  [pot]"));
    }
    if (sweeps[channel].active) {
      Serial.print(F("  [sweep]"));
    }
    Serial.println();
  }
  Serial.print(F("vcc "));
  Serial.print(settings.testerVcc, 3);
  Serial.print(F(" V, vecu "));
  Serial.print(settings.ecuVcc, 3);
  Serial.print(F(" V, rntc "));
  Serial.print(settings.ntcSeriesOhm, 0);
  Serial.println(demoActive ? F(" ohm, demo") : F(" ohm"));
}

void printField(float value, uint8_t decimals) {
  Serial.print(' ');
  Serial.print(value, decimals);
}

// Stan w jednej linii dla programu na PC. Zmiana ukladu pol = nowy numer wersji.
void printData() {
  uint16_t sweepMask = 0;
  uint16_t overrideMask = 0;
  uint16_t clippedMask = 0;
  for (uint8_t channel = 0; channel < CH_COUNT; channel++) {
    bitWrite(sweepMask, channel, sweeps[channel].active);
    bitWrite(overrideMask, channel, voltageOverride[channel] >= 0.0);
    bitWrite(clippedMask, channel, outputClipped[channel]);
  }
  const WheelConfig &wheel = settings.wheel;
  const uint16_t numbers[] = {
    demoActive, settings.potMask, sweepMask, overrideMask, clippedMask, switchMask,
    wheel.teeth, wheel.missing, wheel.camType, wheel.onCam, wheel.inverted
  };
  Serial.print(F("#D 1"));
  printField(actualRpm, 1);
  printField(maxRpmForWheel(), 0);
  for (uint8_t i = 0; i < sizeof(numbers) / sizeof(numbers[0]); i++) {
    Serial.print(' ');
    Serial.print(numbers[i]);
  }
  printField(settings.testerVcc, 3);
  printField(settings.ecuVcc, 3);
  printField(settings.ntcSeriesOhm, 0);
  for (uint8_t channel = 0; channel < CH_COUNT; channel++) {
    printField(settings.values[channel], 2);
  }
  for (uint8_t channel = CH_TPS; channel <= CH_OIL; channel++) {
    printField(voltageOverride[channel] >= 0.0 ? voltageOverride[channel] : channelVoltage(channel), 3);
  }
  Serial.println();
}

int8_t findChannel(const char *name) {
  for (uint8_t channel = 0; channel < CH_COUNT; channel++) {
    if (strcasecmp(name, CHANNELS[channel].name) == 0) {
      return channel;
    }
  }
  return -1;
}

bool parseNumber(const char *text, float &value) {
  char *end;
  value = strtod(text, &end);
  return end != text && *end == '\0';
}

bool commandWheel(uint8_t count, const float *numbers) {
  if (count < 2) {
    return false;
  }
  const float teeth = numbers[0];
  const float missing = numbers[1];
  const float camType = count > 2 ? numbers[2] : settings.wheel.camType;
  const float onCam = count > 3 ? numbers[3] : 0.0;
  const float maxTeeth = onCam > 0.0 ? 255.0 : 128.0;
  if (teeth < 1.0 || teeth > maxTeeth || missing < 0.0 || missing >= teeth
      || camType < 0.0 || camType >= CAM_TYPE_COUNT) {
    return false;
  }
  settings.wheel.teeth = (uint8_t)teeth;
  settings.wheel.missing = (uint8_t)missing;
  settings.wheel.camType = (uint8_t)camType;
  settings.wheel.onCam = onCam > 0.0;
  applyWheel();
  printWheel();
  return true;
}

bool commandSweep(uint8_t count, char **words) {
  if (count == 2 && strcasecmp(words[1], "off") == 0) {
    for (uint8_t channel = 0; channel < CH_COUNT; channel++) {
      sweeps[channel].active = false;
    }
    return true;
  }
  float from;
  float to;
  float seconds;
  const int8_t channel = count == 5 ? findChannel(words[1]) : -1;
  if (channel < 0 || !parseNumber(words[2], from) || !parseNumber(words[3], to)
      || !parseNumber(words[4], seconds) || seconds < 0.1 || seconds > 3600.0) {
    return false;
  }
  takeManualControl(channel);
  sweeps[channel] = {true, from, to, millis(), (uint32_t)(seconds * 1000.0)};
  return true;
}

bool commandPot(const char *name, bool enabled) {
  const bool all = strcasecmp(name, "all") == 0;
  const int8_t selected = findChannel(name);
  if (!all && selected < 0) {
    return false;
  }
  for (uint8_t channel = 0; channel < CH_COUNT; channel++) {
    if (!all && channel != selected) {
      continue;
    }
    takeManualControl(channel);
    if (enabled) {
      potFiltered[channel] = analogRead(A0 + channel) / 1023.0;
      settings.potMask |= 1U << channel;
    }
  }
  return true;
}

bool runCommand(uint8_t count, char **words) {
  const char *command = words[0];
  if (count == 1) {
    if (strcasecmp(command, "help") == 0 || strcmp(command, "?") == 0) {
      printHelp();
      return true;
    }
    if (strcasecmp(command, "status") == 0) {
      printStatus();
      return true;
    }
    if (strcasecmp(command, "dane") == 0) {
      printData();
      return true;
    }
    if (strcasecmp(command, "off") == 0) {
      takeManualControl(CH_RPM);
      setChannel(CH_RPM, 0.0);
      return true;
    }
    if (strcasecmp(command, "save") == 0) {
      saveSettings();
      return true;
    }
    if (strcasecmp(command, "load") == 0 || strcasecmp(command, "def") == 0) {
      demoActive = false;
      memset(sweeps, 0, sizeof(sweeps));
      if (strcasecmp(command, "def") == 0) {
        loadDefaults();
      } else if (!loadSettings()) {
        return false;
      }
      applyAll();
      return true;
    }
    return false;
  }

  if (strcasecmp(command, "sweep") == 0) {
    return commandSweep(count, words);
  }

  float number;
  if (count == 3 && strcasecmp(command, "pot") == 0 && parseNumber(words[2], number)) {
    return commandPot(words[1], number > 0.0);
  }
  if (count == 3 && strcasecmp(command, "v") == 0 && parseNumber(words[2], number)) {
    const int8_t channel = findChannel(words[1]);
    if (channel < 0 || !isAnalog(channel) || number < 0.0 || number > 5.5) {
      return false;
    }
    takeManualControl(channel);
    voltageOverride[channel] = number;
    writeAnalog(channel);
    return true;
  }

  float numbers[4];
  if (count > 5) {
    return false;
  }
  for (uint8_t i = 1; i < count; i++) {
    if (!parseNumber(words[i], numbers[i - 1])) {
      return false;
    }
  }
  if (strcasecmp(command, "kolo") == 0) {
    return commandWheel(count - 1, numbers);
  }
  if (count != 2) {
    return false;
  }

  number = numbers[0];
  const int8_t channel = findChannel(command);
  if (channel >= 0) {
    takeManualControl(channel);
    setChannel(channel, number);
    return true;
  }
  for (uint8_t i = 0; i < SWITCH_COUNT; i++) {
    if (strcasecmp(command, SWITCH_NAMES[i]) == 0) {
      setSwitch(i, number > 0.0);
      return true;
    }
  }
  if (strcasecmp(command, "demo") == 0) {
    memset(sweeps, 0, sizeof(sweeps));
    settings.potMask = 0;
    demoStartMs = millis();
    demoActive = number > 0.0;
    if (!demoActive) {
      setChannel(CH_RPM, 0.0);
      setChannel(CH_VSS, 0.0);
    }
    return true;
  }
  if (strcasecmp(command, "inv") == 0) {
    settings.wheel.inverted = number > 0.0;
    applyWheel();
    return true;
  }
  if (strcasecmp(command, "ubytek") == 0 && number >= 1.0 && number <= 100.0) {
    isrTeethToDrop = (uint8_t)number;
    return true;
  }
  const bool isVcc = strcasecmp(command, "vcc") == 0;
  const bool isEcu = strcasecmp(command, "vecu") == 0;
  if ((isVcc || isEcu) && number >= 4.0 && number <= 5.5) {
    (isVcc ? settings.testerVcc : settings.ecuVcc) = number;
  } else if (strcasecmp(command, "rntc") == 0 && number >= 0.0 && number <= 10000.0) {
    settings.ntcSeriesOhm = number;
  } else {
    return false;
  }
  for (uint8_t analogChannel = CH_TPS; analogChannel <= CH_OIL; analogChannel++) {
    writeAnalog(analogChannel);
  }
  return true;
}

void processLine(char *line) {
  char *words[6];
  uint8_t count = 0;
  for (char *c = line; *c; c++) {
    if (*c == ',') {
      *c = '.';
    }
  }
  for (char *word = strtok(line, " \t"); word && count < 6; word = strtok(NULL, " \t")) {
    words[count++] = word;
  }
  if (count == 0) {
    return;
  }
  Serial.println(runCommand(count, words) ? F("OK") : F("BLAD: zla komenda lub wartosc (help)"));
}

void readSerial() {
  static char line[64];
  static uint8_t length = 0;
  static bool tooLong = false;
  while (Serial.available()) {
    const char c = Serial.read();
    if (c == '\n' || c == '\r') {
      line[length] = '\0';
      if (tooLong) {
        Serial.println(F("BLAD: za dluga linia"));
      } else {
        processLine(line);
      }
      length = 0;
      tooLong = false;
    } else if (length < sizeof(line) - 1) {
      line[length++] = c;
    } else {
      tooLong = true;
    }
  }
}

void runStartupCommands() {
  char commands[] = KOMENDY_STARTOWE;
  char *rest = commands;
  while (rest && *rest) {
    char *next = strchr(rest, ';');
    if (next) {
      *next++ = '\0';
    }
    processLine(rest);
    rest = next;
  }
}

// ======================= START =======================

void setupTimers() {
  ATOMIC_BLOCK(ATOMIC_RESTORESTATE) {
    // Timer1: CTC, TOP = OCR1A, na razie bez zegara
    TCCR1B = _BV(WGM12);
    TCCR1A = COM_BASE;
    TIMSK1 = _BV(OCIE1A);

    // Timer3: licznik swobodny, preskaler 64
    TCCR3A = _BV(COM3B1) | _BV(COM3B0);
    TCCR3B = _BV(CS31) | _BV(CS30);
    OCR3B = TCNT3 + 1000;
    TIFR3 = _BV(OCF3B);
    TIMSK3 = _BV(OCIE3B);

    // Timer4 i Timer5: fast PWM 10 bit, 15,6 kHz
    ICR4 = 1023;
    TCCR4A = _BV(COM4A1) | _BV(COM4B1) | _BV(COM4C1) | _BV(WGM41);
    TCCR4B = _BV(WGM43) | _BV(WGM42) | _BV(CS40);
    ICR5 = 1023;
    TCCR5A = _BV(COM5A1) | _BV(COM5B1) | _BV(COM5C1) | _BV(WGM51);
    TCCR5B = _BV(WGM53) | _BV(WGM52) | _BV(CS50);

    // Timer2: fast PWM 8 bit, 62,5 kHz
    TCCR2A = _BV(COM2A1) | _BV(COM2B1) | _BV(WGM21) | _BV(WGM20);
    TCCR2B = _BV(CS20);
  }
}

void setup() {
  Serial.begin(115200);

  const bool restored = loadSettings();
  if (!restored) {
    loadDefaults();
  }
  setFlex(settings.values[CH_ETH], settings.values[CH_FTEMP]);
  setupTimers();
  applyAll();

  const uint8_t outputs[] = {
    PIN_CRANK, PIN_CAM1, PIN_CAM2, PIN_VSS, PIN_FLEX, PIN_TPS, PIN_MAP,
    PIN_AFR, PIN_CLT, PIN_IAT, PIN_FUEL, PIN_OIL, PIN_AFR2
  };
  for (uint8_t i = 0; i < sizeof(outputs); i++) {
    pinMode(outputs[i], OUTPUT);
  }
  for (uint8_t i = 0; i < SWITCH_COUNT; i++) {
    setSwitch(i, false);
  }

  Serial.println(F("\nTester Speeduino gotowy. Wpisz help, a na start: rpm 900"));
  Serial.println(restored ? F("Ustawienia wczytane z EEPROM") : F("Ustawienia domyslne"));
  printWheel();
  runStartupCommands();
}

void loop() {
  static uint32_t lastTickMs = 0;
  readSerial();
  updateCamPattern();
  const uint32_t now = millis();
  if (now - lastTickMs >= 10) {
    lastTickMs = now;
    updatePots();
    updateSweeps(now);
    updateDemo(now);
  }
}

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


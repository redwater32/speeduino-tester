SPEEDUINO TESTER - Arduino Mega 2560
====================================
Generates crankshaft and camshaft signals, sensor voltages, VSS, flex fuel, and switch inputs. 
Control: via the "TesterSpeeduino.exe" PC application, a serial port monitor (set to 115200 baud; use the "help" command), and/or potentiometers. 

Connection to Speeduino v0.4.4b. "IDC" refers to the pin number on the board's 40-pin connector. 

DIGITAL OUTPUTS (each via a 220-ohm series resistor)
Tester Pin    Signal                         Speeduino v0.4.4b
11         Crank (trigger 1)              IDC 25 (Mega 19)
12         Cam 1 (trigger 2)              IDC 24 (Mega 18)
13         Cam 2 / VVT2 (trigger 3)       J2 pin 1 (Mega 3)
5         VSS (Vehicle Speed ​​Sensor)     J5 pin 4 (Mega 20)
2         Flex fuel (GM type)            IDC 14 (Mega 2)
22         Clutch / Launch (to ground)    IDC 18 (Mega 51)
23         A/C (to ground)                As per TunerStudio
24         N2O (to ground)                As per TunerStudio
25         Spare (to ground)              As per TunerStudio
GND        Ground                         IDC 9, 10, 12, or 23

ANALOG OUTPUTS (PWM; each MUST include an RC filter: 1 kΩ in series + 10 µF to ground)
6         TPS                            IDC 22 (A2)
7         MAP                            IDC 11 (A3)  ! see note below
8         AFR / lambda 1                 IDC 21 (A8)
46         CLT, coolant temperature       IDC 19 (A1)  via a voltage follower (after the filter)
45         IAT, air temperature           IDC 20 (A0)  via a voltage follower (after the filter)
44         fuel pressure                  per TunerStudio, e.g., J5 pin 2 (A10)
9         oil pressure                   per TunerStudio, e.g., J5 pin 1 (A9)
10         AFR / lambda 2                 per TunerStudio

MAP: The output of the MPX4250 sensor on the board (U5, pin 1) is on the same circuit as
IDC 11. Do not connect the tester's MAP output while the sensor is soldered in place. 
Either disconnect its pin 1, or leave the sensor installed and apply pressure via a hose. 

Jumpers: JP2 and JP3 = Hall, JP4 and JP5 = Off (the tester itself provides 0/5 V). 

CLT and IAT: Speeduino has a 2.49 kΩ resistor to +5 V on these inputs; therefore,
a voltage follower using a rail-to-rail op-amp (e.g., MCP6002, 5 V) is required
after the RC filter. Without a follower: use a 220 Ω + 47 µF filter and the
command "rntc 245" (220 + approx. 25 Ω from the pin itself). The program will then compensate for the pull-up, but the maximum temperature is approximately 88°C.

POTENTIOMETERS (optional; 10 kΩ between 5V and GND, with the wiper connected to the pin); enabled via the command "pot <channel> 1":
A0 rpm, A1 tps, A2 map, A3 clt, A4 iat, A5 afr, A6 afr2, A7 fuel, A8 oil,
A9 vss, A10 eth, A11 ftemp, A12 cam1, A13 cam2

IMPORTANT: Connect the grounds of both boards. Do not connect anything exceeding 5V to the tester's outputs.
When the RPM is > 0, Speeduino will activate the ignition coils, injectors, and fuel pump. Ensure these are disconnected when working on a vehicle.
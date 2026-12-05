**[English](README.md) | [Русский](README.ru.md)**

# CrystalOSD

[![Платформа](https://img.shields.io/badge/Платформа-Windows%2011%20x64-0078D4?style=flat-square&logo=windows11)](https://www.microsoft.com/windows)
[![.NET](https://img.shields.io/badge/.NET-8.0%20WinUI%203-512BD4?style=flat-square&logo=dotnet)](https://dotnet.microsoft.com/)
[![Лицензия](https://img.shields.io/badge/Лицензия-MIT-22C55E?style=flat-square)](LICENSE)
[![Релиз](https://img.shields.io/badge/Релиз-v1.1.0-ffffff?style=flat-square)](https://github.com/shherleee/CrystalOSD/releases)

Минималистичный нативный оверлей игровой телеметрии для Windows 11 с физическим эффектом **Apple Liquid Glass (iOS 26)** — реальным оптическим преломлением фона, 3-канальной хроматической дисперсией RGB, матовым стеклом и строгой табличной типографикой на базе **WinUI 3 + Win2D (Direct2D 1.3)** и **RivaTuner Statistics Server (RTSS)**.

<!-- Замените на реальный скриншот оверлея -->
![Скриншот CrystalOSD](docs/preview.png)

## Возможности

- **Физическая оптика Apple Liquid Glass**: преломление живого фона по процедурной карте нормалей выпуклой линзы (`DisplacementMapEffect` на GPU), 3-канальная хроматическая дисперсия RGB, размытие по Гауссу, матовость (Frost), направленная глянцевая фаска под 34°, пресеты тем и цветное тонирование стекла.
- **Точная игровая телеметрия RTSS**: прямое чтение `RTSSSharedMemoryV2` — **AVG FPS**, **1% LOW**, **0.1% LOW**, **Фреймтайм (MS)**, плавный Win2D-график фреймтайма, очистка названий игр (`FORTNITE` вместо `FortniteClient-Win64-Shipping`) и фильтр фоновых программ.
- **Датчики железа**: нативный **NVIDIA NVML** для GPU (загрузка, температура, VRAM), температура процессора из **MSI Afterburner (`MAHMSharedMemory`)**, а также лёгкие Win32-датчики CPU и RAM.
- **Полный пропуск кликов и видимость в OBS**: клики и наведение мыши проходят насквозь в игру (`WS_EX_TRANSPARENT | WS_EX_LAYERED`), удобный режим перетаскивания мышкой, глобальный хоткей (`Alt + Shift + H`) и захват через Windows Magnification API для видимости на скриншотах и записи.
- **Идеальное масштабирование**: пропорциональный `Viewbox` от `0.70×` до `1.50×` без обрезки метрик и поломки вёрстки.
- **Двуязычный интерфейс и портативность**: мгновенное переключение **Русский / English** без перезапуска и сохранение `hud_config.json` прямо рядом с `.exe`.

## Скачивание и быстрый запуск

Вам не нужно устанавливать .NET SDK или компилировать код вручную:

1. Перейдите в раздел **[Releases](https://github.com/shherleee/CrystalOSD/releases)** справа на странице репозитория.
2. Скачайте актуальный архив **CrystalOSD-v1.1.1-win-x64.zip**.
4. Распакуйте архив в любую удобную папку (например, C:\Tools\CrystalOSD).
5. Убедитесь, что у вас установлен и запущен **[MSI Afterburner + RivaTuner Statistics Server (RTSS)](https://msi.com/Landing/afterburner)**.
6. Запустите **LiquidHUD.exe** — оверлей появится на экране, а все параметры настраиваются через иконку в системном трее.

## Требования

- **Windows 11 (x64)** (поддерживается Windows 10 19041+)
- **[MSI Afterburner + RivaTuner Statistics Server (RTSS)](https://www.msi.com/Landing/afterburner)** в фоне для отображения FPS игр и температуры процессора.
- *(Опционально)* Драйвер NVIDIA (`nvml.dll`) для датчиков видеокарты.

## Сборка из исходного кода

Убедитесь, что установлен [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0):

```powershell
# Прямой запуск в Release (Unpackaged WinUI 3, без MSIX)
dotnet run -c Release
```

### Сборка портативной версии (для отправки друзьям / релиза на GitHub)

```powershell
dotnet publish -c Release -r win-x64 -o .\CrystalOSD_Portable
```

Готовую папку `CrystalOSD_Portable` можно заархивировать в `.zip` — приложение запустится на любом ПК с Windows 11 без установки .NET и Windows App SDK.

## Управление

- **Иконка в системном трее**: двойной клик открывает настройки; правый клик — быстрое меню (Показать/Скрыть, Режим перетаскивания, Демо-режим, Сбросить позицию, Выход).
- **Хоткей по умолчанию**: `Alt + Shift + H` (переназначается в настройках).

#pragma once

#include <windows.h>
#include <algorithm>
#include <cmath>
#include <cstdint>
#include "ManagedHost.h"

namespace SharpEngine::Windows
{
    // Dynamic XInput loader with radial stick deadzones and trigger deadzone.
    // Excluded from Server builds and never statically links xinput*.lib.
    class XInputGamepad
    {
    public:
        static constexpr uint32_t MaxSlots = 4;

        ~XInputGamepad()
        {
            Shutdown();
        }

        bool Initialize()
        {
            if (Initialized)
            {
                return GetStateProc != nullptr;
            }
            Initialized = true;

            static constexpr const wchar_t* LibraryNames[] =
            {
                L"xinput1_4.dll",
                L"xinput9_1_0.dll",
                L"xinput1_3.dll",
            };

            for (const wchar_t* Name : LibraryNames)
            {
                HMODULE Candidate = LoadLibraryW(Name);
                if (Candidate == nullptr)
                {
                    continue;
                }

                auto GetProc = reinterpret_cast<XInputGetStateFn>(
                    GetProcAddress(Candidate, "XInputGetState"));
                auto SetProc = reinterpret_cast<XInputSetStateFn>(
                    GetProcAddress(Candidate, "XInputSetState"));
                if (GetProc != nullptr)
                {
                    Module = Candidate;
                    GetStateProc = GetProc;
                    SetStateProc = SetProc;
                    return true;
                }

                FreeLibrary(Candidate);
            }

            return false;
        }

        void Shutdown()
        {
            if (SetStateProc != nullptr)
            {
                XInputRawVibration Zero{};
                for (uint32_t Index = 0; Index < MaxSlots; ++Index)
                {
                    if (VibrationActive[Index])
                    {
                        SetStateProc(Index, &Zero);
                        VibrationActive[Index] = false;
                    }
                }
            }
            if (Module != nullptr)
            {
                FreeLibrary(Module);
                Module = nullptr;
            }
            GetStateProc = nullptr;
            SetStateProc = nullptr;
            Initialized = false;
        }

        bool IsAvailable()
        {
            if (!Initialized)
            {
                Initialize();
            }
            return GetStateProc != nullptr;
        }

        bool GetState(uint32_t UserIndex, NativeGamepadState& OutState)
        {
            OutState = {};
            if (UserIndex >= MaxSlots)
            {
                return false;
            }
            if (!IsAvailable())
            {
                return false;
            }

            XInputRawState Raw{};
            const DWORD Result = GetStateProc(UserIndex, &Raw);
            if (Result != ERROR_SUCCESS)
            {
                OutState.Connected = 0;
                return true;
            }

            OutState.Connected = 1;
            OutState.PacketNumber = Raw.PacketNumber;
            OutState.Buttons = TranslateButtons(Raw.Gamepad.Buttons);
            ApplyRadialDeadzone(
                Raw.Gamepad.ThumbLX,
                Raw.Gamepad.ThumbLY,
                LeftStickDeadzone,
                OutState.LeftStickX,
                OutState.LeftStickY);
            ApplyRadialDeadzone(
                Raw.Gamepad.ThumbRX,
                Raw.Gamepad.ThumbRY,
                RightStickDeadzone,
                OutState.RightStickX,
                OutState.RightStickY);
            OutState.LeftTrigger = ApplyTriggerDeadzone(Raw.Gamepad.LeftTrigger);
            OutState.RightTrigger = ApplyTriggerDeadzone(Raw.Gamepad.RightTrigger);
            OutState.Reserved = 0;
            return true;
        }

        bool SetVibration(uint32_t UserIndex, float LeftMotor, float RightMotor)
        {
            if (UserIndex >= MaxSlots)
            {
                return false;
            }
            if (!Initialized)
            {
                Initialize();
            }
            if (SetStateProc == nullptr)
            {
                return false;
            }

            const float ClampedLeft = ClampUnit(LeftMotor);
            const float ClampedRight = ClampUnit(RightMotor);
            XInputRawVibration Vibration{};
            Vibration.LeftMotorSpeed = static_cast<WORD>(std::lround(ClampedLeft * 65535.0f));
            Vibration.RightMotorSpeed = static_cast<WORD>(std::lround(ClampedRight * 65535.0f));
            const DWORD Result = SetStateProc(UserIndex, &Vibration);
            if (Result != ERROR_SUCCESS)
            {
                VibrationActive[UserIndex] = false;
                return false;
            }

            VibrationActive[UserIndex] =
                Vibration.LeftMotorSpeed != 0 || Vibration.RightMotorSpeed != 0;
            return true;
        }

    private:
        struct XInputRawGamepad
        {
            WORD Buttons;
            BYTE LeftTrigger;
            BYTE RightTrigger;
            SHORT ThumbLX;
            SHORT ThumbLY;
            SHORT ThumbRX;
            SHORT ThumbRY;
        };

        struct XInputRawState
        {
            DWORD PacketNumber;
            XInputRawGamepad Gamepad;
        };

        struct XInputRawVibration
        {
            WORD LeftMotorSpeed;
            WORD RightMotorSpeed;
        };

        using XInputGetStateFn = DWORD(WINAPI*)(DWORD UserIndex, XInputRawState* State);
        using XInputSetStateFn = DWORD(WINAPI*)(DWORD UserIndex, XInputRawVibration* Vibration);

        static constexpr float LeftStickDeadzone = 7849.0f / 32767.0f;
        static constexpr float RightStickDeadzone = 8689.0f / 32767.0f;
        static constexpr float TriggerDeadzone = 30.0f / 255.0f;

        static float ClampUnit(float Value)
        {
            if (!std::isfinite(Value))
            {
                return 0.0f;
            }
            return std::clamp(Value, 0.0f, 1.0f);
        }

        static uint32_t TranslateButtons(WORD RawButtons)
        {
            uint32_t Mask = 0;
            if ((RawButtons & 0x0001u) != 0)
            {
                Mask |= (1u << 0);
            }
            if ((RawButtons & 0x0002u) != 0)
            {
                Mask |= (1u << 1);
            }
            if ((RawButtons & 0x0004u) != 0)
            {
                Mask |= (1u << 2);
            }
            if ((RawButtons & 0x0008u) != 0)
            {
                Mask |= (1u << 3);
            }
            if ((RawButtons & 0x0010u) != 0)
            {
                Mask |= (1u << 4);
            }
            if ((RawButtons & 0x0020u) != 0)
            {
                Mask |= (1u << 5);
            }
            if ((RawButtons & 0x0040u) != 0)
            {
                Mask |= (1u << 6);
            }
            if ((RawButtons & 0x0080u) != 0)
            {
                Mask |= (1u << 7);
            }
            if ((RawButtons & 0x0100u) != 0)
            {
                Mask |= (1u << 8);
            }
            if ((RawButtons & 0x0200u) != 0)
            {
                Mask |= (1u << 9);
            }
            if ((RawButtons & 0x1000u) != 0)
            {
                Mask |= (1u << 10);
            }
            if ((RawButtons & 0x2000u) != 0)
            {
                Mask |= (1u << 11);
            }
            if ((RawButtons & 0x4000u) != 0)
            {
                Mask |= (1u << 12);
            }
            if ((RawButtons & 0x8000u) != 0)
            {
                Mask |= (1u << 13);
            }
            return Mask;
        }

        static void ApplyRadialDeadzone(SHORT RawX, SHORT RawY, float Deadzone,
            float& OutX, float& OutY)
        {
            const float NormX = std::clamp(static_cast<float>(RawX) / 32767.0f, -1.0f, 1.0f);
            const float NormY = std::clamp(static_cast<float>(RawY) / 32767.0f, -1.0f, 1.0f);
            const float Magnitude = std::sqrt(NormX * NormX + NormY * NormY);
            if (Magnitude <= Deadzone || Magnitude <= 0.0f)
            {
                OutX = 0.0f;
                OutY = 0.0f;
                return;
            }
            const float ClampedMagnitude = (std::min)(Magnitude, 1.0f);
            const float Rescaled = (ClampedMagnitude - Deadzone) / (1.0f - Deadzone);
            OutX = std::clamp((NormX / Magnitude) * Rescaled, -1.0f, 1.0f);
            OutY = std::clamp((NormY / Magnitude) * Rescaled, -1.0f, 1.0f);
        }

        static float ApplyTriggerDeadzone(BYTE RawTrigger)
        {
            const float Normalized = static_cast<float>(RawTrigger) / 255.0f;
            if (Normalized <= TriggerDeadzone)
            {
                return 0.0f;
            }
            return std::clamp((Normalized - TriggerDeadzone) / (1.0f - TriggerDeadzone), 0.0f, 1.0f);
        }

        HMODULE Module = nullptr;
        XInputGetStateFn GetStateProc = nullptr;
        XInputSetStateFn SetStateProc = nullptr;
        bool Initialized = false;
        bool VibrationActive[MaxSlots]{};
    };
}

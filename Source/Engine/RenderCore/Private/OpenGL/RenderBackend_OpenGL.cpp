#include "RenderBackend_OpenGL.h"
#include "GpuSceneRenderer_OpenGL.h"
#include "SharpGl3.h"

#include "../../../Logging/EngineLog.h"
#include "../../Public/RenderCore.h"
#include "../RenderCapture.h"

#ifndef SHARPENGINE_GAME
#include "../../../UI/RmlUiRenderAdapter.h"
#endif

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstring>
#include <string>
#include <unordered_map>
#include <unordered_set>

namespace
{
    uint32_t GOpenGL3SurfaceCount = 0;

    using SwapIntervalFunction = BOOL(WINAPI*)(int);
    using GetSwapIntervalFunction = int(WINAPI*)();

    constexpr const char* UiVertexShaderSource = R"(#version 330 core
layout(location = 0) in vec2 InPosition;
layout(location = 1) in vec2 InTexCoord;
layout(location = 2) in vec4 InColor;

uniform mat4 uTransform;
uniform vec2 uTranslate;

out vec2 FragTexCoord;
out vec4 FragColor;

void main()
{
    FragTexCoord = InTexCoord;
    FragColor = InColor;
    vec2 Translated = InPosition + uTranslate;
    gl_Position = uTransform * vec4(Translated, 0.0, 1.0);
}
)";

    constexpr const char* UiFragmentShaderSource = R"(#version 330 core
uniform sampler2D uTexture;

in vec2 FragTexCoord;
in vec4 FragColor;

out vec4 FinalColor;

void main()
{
    FinalColor = FragColor * texture(uTexture, FragTexCoord);
}
)";

    struct ScopedGlContext
    {
        HDC PreviousDc = nullptr;
        HGLRC PreviousContext = nullptr;
        bool Switched = false;

        ScopedGlContext(HDC TargetDc, HGLRC TargetContext)
        {
            PreviousDc = wglGetCurrentDC();
            PreviousContext = wglGetCurrentContext();
            if (TargetContext != nullptr &&
                (PreviousContext != TargetContext || PreviousDc != TargetDc))
            {
                Switched = wglMakeCurrent(TargetDc, TargetContext) != FALSE;
            }
        }

        ~ScopedGlContext()
        {
            if (Switched)
            {
                wglMakeCurrent(PreviousDc, PreviousContext);
            }
        }
    };

    void DrawVertices(GLenum Primitive, const RenderDrawList& List)
    {
        if (!List.Vertices || List.VertexCount == 0)
        {
            return;
        }

        glBegin(Primitive);
        for (uint32_t Index = 0; Index < List.VertexCount; ++Index)
        {
            const auto& Vertex = List.Vertices[Index];
            glColor4f(Vertex.R, Vertex.G, Vertex.B, Vertex.A);
            glVertex3f(Vertex.X, Vertex.Y, Vertex.Z);
        }
        glEnd();
    }

    GLuint CompileUiShader(GLenum Type, const char* Source)
    {
        const GLuint Shader = glCreateShader(Type);
        if (!Shader)
        {
            return 0;
        }
        glShaderSource(Shader, 1, &Source, nullptr);
        glCompileShader(Shader);
        GLint Compiled = GL_FALSE;
        glGetShaderiv(Shader, GL_COMPILE_STATUS, &Compiled);
        if (Compiled == GL_TRUE)
        {
            return Shader;
        }
        GLint Length = 0;
        glGetShaderiv(Shader, GL_INFO_LOG_LENGTH, &Length);
        std::string Message(static_cast<size_t>((std::max)(Length, 1)), '\0');
        glGetShaderInfoLog(Shader, Length, nullptr, Message.data());
        EngineLog::Error("RenderCore", "OpenGL UI shader compile failed: " + Message);
        glDeleteShader(Shader);
        return 0;
    }

    void MultiplyMatrix4x4ColMajor(const float Left[16], const float Right[16], float Out[16])
    {
        for (int Column = 0; Column < 4; ++Column)
        {
            for (int Row = 0; Row < 4; ++Row)
            {
                Out[Column * 4 + Row] =
                    Left[0 * 4 + Row] * Right[Column * 4 + 0] +
                    Left[1 * 4 + Row] * Right[Column * 4 + 1] +
                    Left[2 * 4 + Row] * Right[Column * 4 + 2] +
                    Left[3 * 4 + Row] * Right[Column * 4 + 3];
            }
        }
    }

    class NativeUiRenderer_OpenGL final : public INativeUiRenderer
    {
    public:
        NativeUiRenderer_OpenGL(HDC TargetDc, HGLRC TargetContext)
            : Dc(TargetDc)
            , Context(TargetContext)
        {
            SetViewport(1, 1);
        }

        ~NativeUiRenderer_OpenGL() override
        {
            Shutdown();
        }

        bool Initialize()
        {
            ScopedGlContext Guard(Dc, Context);
            const GLuint VertexShader = CompileUiShader(GL_VERTEX_SHADER, UiVertexShaderSource);
            const GLuint FragmentShader = CompileUiShader(GL_FRAGMENT_SHADER, UiFragmentShaderSource);
            if (!VertexShader || !FragmentShader)
            {
                if (VertexShader)
                {
                    glDeleteShader(VertexShader);
                }
                if (FragmentShader)
                {
                    glDeleteShader(FragmentShader);
                }
                return false;
            }
            Program = glCreateProgram();
            glAttachShader(Program, VertexShader);
            glAttachShader(Program, FragmentShader);
            glLinkProgram(Program);
            glDeleteShader(VertexShader);
            glDeleteShader(FragmentShader);

            GLint Linked = GL_FALSE;
            glGetProgramiv(Program, GL_LINK_STATUS, &Linked);
            if (Linked != GL_TRUE)
            {
                GLint Length = 0;
                glGetProgramiv(Program, GL_INFO_LOG_LENGTH, &Length);
                std::string Message(static_cast<size_t>((std::max)(Length, 1)), '\0');
                glGetProgramInfoLog(Program, Length, nullptr, Message.data());
                EngineLog::Error("RenderCore", "OpenGL UI program link failed: " + Message);
                glDeleteProgram(Program);
                Program = 0;
                return false;
            }

            TransformLocation = glGetUniformLocation(Program, "uTransform");
            TranslateLocation = glGetUniformLocation(Program, "uTranslate");
            TextureLocation = glGetUniformLocation(Program, "uTexture");

            const std::array<uint8_t, 4> WhitePixel =
            {
                255, 255, 255, 255
            };
            glGenTextures(1, &WhiteTexture);
            glBindTexture(GL_TEXTURE_2D, WhiteTexture);
            glPixelStorei(GL_UNPACK_ALIGNMENT, 1);
            glTexImage2D(GL_TEXTURE_2D, 0, GL_RGBA8, 1, 1, 0, GL_RGBA, GL_UNSIGNED_BYTE, WhitePixel.data());
            glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_NEAREST);
            glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_NEAREST);
            glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
            glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);
            glBindTexture(GL_TEXTURE_2D, 0);

            Ready = Program != 0 && WhiteTexture != 0;
            return Ready;
        }

        void Shutdown()
        {
            if (!Context)
            {
                return;
            }
            ScopedGlContext Guard(Dc, Context);
            for (const auto& Pair : Geometries)
            {
                const auto& Entry = Pair.second;
                if (Entry.Vao)
                {
                    glDeleteVertexArrays(1, &Entry.Vao);
                }
                if (Entry.Vbo)
                {
                    glDeleteBuffers(1, &Entry.Vbo);
                }
                if (Entry.Ibo)
                {
                    glDeleteBuffers(1, &Entry.Ibo);
                }
            }
            Geometries.clear();

            for (const GLuint TexId : OwnedTextures)
            {
                if (TexId)
                {
                    glDeleteTextures(1, &TexId);
                }
            }
            OwnedTextures.clear();

            if (WhiteTexture)
            {
                glDeleteTextures(1, &WhiteTexture);
                WhiteTexture = 0;
            }
            if (Program)
            {
                glDeleteProgram(Program);
                Program = 0;
            }
            Ready = false;
            Context = nullptr;
            Dc = nullptr;
        }

        void SetViewport(int32_t NewWidth, int32_t NewHeight)
        {
            ViewportWidth = (std::max)(NewWidth, 1);
            ViewportHeight = (std::max)(NewHeight, 1);
            std::memset(Projection, 0, sizeof(Projection));
            Projection[0] = 2.0f / static_cast<float>(ViewportWidth);
            Projection[5] = -2.0f / static_cast<float>(ViewportHeight);
            Projection[10] = -0.0001f;
            Projection[12] = -1.0f;
            Projection[13] = 1.0f;
            Projection[15] = 1.0f;
            UpdateCombinedTransform();
            StateDirty = true;
        }

        void BeginFrame()
        {
            DrawCalls = 0;
            ScissorEnabled = false;
            ScissorRect = {};
            HasCustomTransform = false;
            UpdateCombinedTransform();
            StateDirty = true;

            glBindFramebuffer(GL_FRAMEBUFFER, 0);
            glViewport(0, 0, ViewportWidth, ViewportHeight);
            glDisable(GL_SCISSOR_TEST);
            glDisable(GL_CULL_FACE);
            glDisable(GL_DEPTH_TEST);
            glDisable(GL_STENCIL_TEST);
            glDisable(GL_FRAMEBUFFER_SRGB);
            glColorMask(GL_TRUE, GL_TRUE, GL_TRUE, GL_TRUE);
            glDepthMask(GL_TRUE);
            glEnable(GL_BLEND);
            glBlendEquation(GL_FUNC_ADD);
            glBlendFunc(GL_ONE, GL_ONE_MINUS_SRC_ALPHA);
            glClearColor(0.0f, 0.0f, 0.0f, 1.0f);
            glClear(GL_COLOR_BUFFER_BIT | GL_DEPTH_BUFFER_BIT);
        }

        void EndFrame()
        {
            glDisable(GL_SCISSOR_TEST);
            glBindVertexArray(0);
            glBindTexture(GL_TEXTURE_2D, 0);
            glUseProgram(0);
            StateDirty = true;
        }

        void InvalidateState() { StateDirty = true; }
        uint32_t GetDrawCalls() const { return DrawCalls; }

        NativeUiGeometryHandle CompileGeometry(
            const NativeUiVertex* Vertices,
            uint32_t VertexCount,
            const int32_t* Indices,
            uint32_t IndexCount) override
        {
            if (!Ready || !Vertices || VertexCount == 0 || !Indices || IndexCount == 0)
            {
                return 0;
            }
            ScopedGlContext Guard(Dc, Context);
            GeometryRecord Record{};
            glGenVertexArrays(1, &Record.Vao);
            glGenBuffers(1, &Record.Vbo);
            glGenBuffers(1, &Record.Ibo);
            if (!Record.Vao || !Record.Vbo || !Record.Ibo)
            {
                if (Record.Vao)
                {
                    glDeleteVertexArrays(1, &Record.Vao);
                }
                if (Record.Vbo)
                {
                    glDeleteBuffers(1, &Record.Vbo);
                }
                if (Record.Ibo)
                {
                    glDeleteBuffers(1, &Record.Ibo);
                }
                return 0;
            }

            glBindVertexArray(Record.Vao);
            glBindBuffer(GL_ARRAY_BUFFER, Record.Vbo);
            glBufferData(
                GL_ARRAY_BUFFER,
                static_cast<GLsizeiptr>(sizeof(NativeUiVertex) * VertexCount),
                Vertices,
                GL_STATIC_DRAW);

            glEnableVertexAttribArray(0);
            glVertexAttribPointer(
                0,
                2,
                GL_FLOAT,
                GL_FALSE,
                sizeof(NativeUiVertex),
                reinterpret_cast<const void*>(offsetof(NativeUiVertex, X)));

            glEnableVertexAttribArray(1);
            glVertexAttribPointer(
                1,
                2,
                GL_FLOAT,
                GL_FALSE,
                sizeof(NativeUiVertex),
                reinterpret_cast<const void*>(offsetof(NativeUiVertex, U)));

            glEnableVertexAttribArray(2);
            glVertexAttribPointer(
                2,
                4,
                GL_UNSIGNED_BYTE,
                GL_TRUE,
                sizeof(NativeUiVertex),
                reinterpret_cast<const void*>(offsetof(NativeUiVertex, R)));

            glBindBuffer(GL_ELEMENT_ARRAY_BUFFER, Record.Ibo);
            glBufferData(
                GL_ELEMENT_ARRAY_BUFFER,
                static_cast<GLsizeiptr>(sizeof(int32_t) * IndexCount),
                Indices,
                GL_STATIC_DRAW);

            glBindVertexArray(0);
            glBindBuffer(GL_ARRAY_BUFFER, 0);

            Record.IndexCount = static_cast<GLsizei>(IndexCount);
            const NativeUiGeometryHandle Handle = ++NextGeometryHandle;
            Geometries.emplace(Handle, Record);
            return Handle;
        }

        void ReleaseGeometry(NativeUiGeometryHandle Handle) override
        {
            if (!Handle)
            {
                return;
            }
            const auto Found = Geometries.find(Handle);
            if (Found == Geometries.end())
            {
                return;
            }
            ScopedGlContext Guard(Dc, Context);
            const auto& Record = Found->second;
            if (Record.Vao)
            {
                glDeleteVertexArrays(1, &Record.Vao);
            }
            if (Record.Vbo)
            {
                glDeleteBuffers(1, &Record.Vbo);
            }
            if (Record.Ibo)
            {
                glDeleteBuffers(1, &Record.Ibo);
            }
            Geometries.erase(Found);
        }

        NativeUiTextureHandle CreateTexture(
            const uint8_t* PremultipliedRgba,
            int32_t Width,
            int32_t Height) override
        {
            if (!Ready || !PremultipliedRgba || Width <= 0 || Height <= 0)
            {
                return 0;
            }
            ScopedGlContext Guard(Dc, Context);
            GLuint TextureId = 0;
            glGenTextures(1, &TextureId);
            if (!TextureId)
            {
                return 0;
            }
            glActiveTexture(GL_TEXTURE0);
            glBindTexture(GL_TEXTURE_2D, TextureId);
            glPixelStorei(GL_UNPACK_ALIGNMENT, 1);
            glTexImage2D(
                GL_TEXTURE_2D,
                0,
                GL_RGBA8,
                Width,
                Height,
                0,
                GL_RGBA,
                GL_UNSIGNED_BYTE,
                PremultipliedRgba);
            glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_LINEAR);
            glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_LINEAR);
            glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_REPEAT);
            glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_REPEAT);
            glBindTexture(GL_TEXTURE_2D, 0);

            OwnedTextures.insert(TextureId);
            return static_cast<NativeUiTextureHandle>(TextureId);
        }

        void ReleaseTexture(NativeUiTextureHandle Handle) override
        {
            if (!Handle)
            {
                return;
            }
            const GLuint TextureId = static_cast<GLuint>(Handle);
            const auto Found = OwnedTextures.find(TextureId);
            if (Found == OwnedTextures.end())
            {
                return;
            }
            ScopedGlContext Guard(Dc, Context);
            glDeleteTextures(1, &TextureId);
            OwnedTextures.erase(Found);
        }

        void SetScissor(bool Enabled, const NativeUiScissorRect& Rect) override
        {
            ScissorEnabled = Enabled;
            ScissorRect = Rect;
            ApplyScissorState();
        }

        void SetTransform(const float* Matrix4x4ColMajorOrNull) override
        {
            if (Matrix4x4ColMajorOrNull)
            {
                std::memcpy(CustomTransform, Matrix4x4ColMajorOrNull, sizeof(CustomTransform));
                HasCustomTransform = true;
            }
            else
            {
                HasCustomTransform = false;
            }
            UpdateCombinedTransform();
        }

        void DrawGeometry(
            NativeUiGeometryHandle Geometry,
            float TranslateX,
            float TranslateY,
            NativeUiTextureHandle Texture) override
        {
            if (!Ready || !Geometry)
            {
                return;
            }
            const auto Found = Geometries.find(Geometry);
            if (Found == Geometries.end())
            {
                return;
            }

            if (StateDirty)
            {
                glBindFramebuffer(GL_FRAMEBUFFER, 0);
                glViewport(0, 0, ViewportWidth, ViewportHeight);
                glDisable(GL_CULL_FACE);
                glDisable(GL_DEPTH_TEST);
                glDisable(GL_STENCIL_TEST);
                glDisable(GL_FRAMEBUFFER_SRGB);
                glEnable(GL_BLEND);
                glBlendEquation(GL_FUNC_ADD);
                glBlendFunc(GL_ONE, GL_ONE_MINUS_SRC_ALPHA);
                ApplyScissorState();
                glUseProgram(Program);
                glUniform1i(TextureLocation, 0);
                glUniformMatrix4fv(TransformLocation, 1, GL_FALSE, CombinedTransform);
                StateDirty = false;
                TransformDirty = false;
            }
            else if (TransformDirty)
            {
                glUniformMatrix4fv(TransformLocation, 1, GL_FALSE, CombinedTransform);
                TransformDirty = false;
            }

            glUniform2f(TranslateLocation, TranslateX, TranslateY);
            glActiveTexture(GL_TEXTURE0);
            const GLuint BoundTexture = Texture != 0 ? static_cast<GLuint>(Texture) : WhiteTexture;
            glBindTexture(GL_TEXTURE_2D, BoundTexture);
            glBindVertexArray(Found->second.Vao);
            glDrawElements(GL_TRIANGLES, Found->second.IndexCount, GL_UNSIGNED_INT, nullptr);
            glBindVertexArray(0);
            glBindTexture(GL_TEXTURE_2D, 0);
            ++DrawCalls;
        }

    private:
        struct GeometryRecord
        {
            GLuint Vao = 0;
            GLuint Vbo = 0;
            GLuint Ibo = 0;
            GLsizei IndexCount = 0;
        };

        void UpdateCombinedTransform()
        {
            if (HasCustomTransform)
            {
                MultiplyMatrix4x4ColMajor(Projection, CustomTransform, CombinedTransform);
            }
            else
            {
                std::memcpy(CombinedTransform, Projection, sizeof(CombinedTransform));
            }
            TransformDirty = true;
        }

        void ApplyScissorState()
        {
            if (!ScissorEnabled)
            {
                glDisable(GL_SCISSOR_TEST);
                return;
            }
            const int32_t Left = std::clamp(ScissorRect.X, 0, ViewportWidth);
            const int32_t Top = std::clamp(ScissorRect.Y, 0, ViewportHeight);
            const int32_t Right = std::clamp(ScissorRect.X + ScissorRect.Width, 0, ViewportWidth);
            const int32_t Bottom = std::clamp(ScissorRect.Y + ScissorRect.Height, 0, ViewportHeight);
            const int32_t ClampedWidth = (std::max)(0, Right - Left);
            const int32_t ClampedHeight = (std::max)(0, Bottom - Top);
            const int32_t GlY = ViewportHeight - Bottom;
            glEnable(GL_SCISSOR_TEST);
            glScissor(Left, GlY, ClampedWidth, ClampedHeight);
        }

        HDC Dc = nullptr;
        HGLRC Context = nullptr;
        GLuint Program = 0;
        GLuint WhiteTexture = 0;
        GLint TransformLocation = -1;
        GLint TranslateLocation = -1;
        GLint TextureLocation = -1;
        int32_t ViewportWidth = 1;
        int32_t ViewportHeight = 1;
        float Projection[16]{};
        float CustomTransform[16]{};
        float CombinedTransform[16]{};
        bool HasCustomTransform = false;
        bool TransformDirty = true;
        bool StateDirty = true;
        bool ScissorEnabled = false;
        NativeUiScissorRect ScissorRect{};
        bool Ready = false;
        uint32_t DrawCalls = 0;
        NativeUiGeometryHandle NextGeometryHandle = 0;
        std::unordered_map<NativeUiGeometryHandle, GeometryRecord> Geometries;
        std::unordered_set<GLuint> OwnedTextures;
    };
} // namespace

struct RenderBackend_OpenGL::Surface
{
    std::unique_ptr<NativeUiRenderer_OpenGL> NativeRenderer;
#ifndef SHARPENGINE_GAME
    std::unique_ptr<RmlUiRenderAdapter> RmlAdapter;
#endif
    GpuSceneRenderer_OpenGL SceneRenderer;
    HWND Window = nullptr;
    HDC Dc = nullptr;
    HGLRC Context = nullptr;
    bool Gl3Loaded = false;
    bool Presented = false;
    bool GpuSceneRendered = false;

    ~Surface()
    {
        if (Context)
        {
            wglMakeCurrent(Dc, Context);
            SceneRenderer.Shutdown();
#ifndef SHARPENGINE_GAME
            RmlAdapter.reset();
#endif
            NativeRenderer.reset();
            if (Gl3Loaded && GOpenGL3SurfaceCount > 0 && --GOpenGL3SurfaceCount == 0)
            {
                SharpGl3::Shutdown();
            }
            if (wglGetCurrentContext() == Context)
            {
                wglMakeCurrent(nullptr, nullptr);
            }
            wglDeleteContext(Context);
        }
        if (Dc && Window)
        {
            ReleaseDC(Window, Dc);
        }
    }
};

RenderBackend_OpenGL::RenderBackend_OpenGL() = default;
RenderBackend_OpenGL::~RenderBackend_OpenGL() { Shutdown(); }

bool RenderBackend_OpenGL::Initialize(const RenderInitDesc* Desc)
{
    if (!Desc || !Desc->WindowHandle || !Desc->Width || !Desc->Height)
    {
        return false;
    }
    if (Desc->EnableValidation)
    {
        EngineLog::Error("RenderCore",
            "Render validation is only available for Vulkan Debug builds");
        return false;
    }
    State = std::make_unique<Surface>();
    State->Window = static_cast<HWND>(Desc->WindowHandle);
    State->Dc = GetDC(State->Window);
    if (!State->Dc)
    {
        return false;
    }
    PIXELFORMATDESCRIPTOR Format{};
    Format.nSize = sizeof(Format);
    Format.nVersion = 1;
    Format.dwFlags = PFD_DRAW_TO_WINDOW | PFD_SUPPORT_OPENGL | PFD_DOUBLEBUFFER;
    Format.iPixelType = PFD_TYPE_RGBA;
    Format.cColorBits = 32;
    Format.cDepthBits = 24;
    Format.cStencilBits = 8;
    const int PixelFormat = ChoosePixelFormat(State->Dc, &Format);
    if (!PixelFormat || !SetPixelFormat(State->Dc, PixelFormat, &Format))
    {
        return false;
    }
    State->Context = wglCreateContext(State->Dc);
    if (!State->Context || !MakeCurrent())
    {
        return false;
    }
    std::string LoaderMessage;
    if (GOpenGL3SurfaceCount == 0 && !SharpGl3::Initialize(&LoaderMessage))
    {
        EngineLog::Error("RenderCore", "OpenGL 3 initialization failed: " + LoaderMessage);
        return false;
    }
    ++GOpenGL3SurfaceCount;
    State->Gl3Loaded = true;

    const auto SwapInterval = reinterpret_cast<SwapIntervalFunction>(
        wglGetProcAddress("wglSwapIntervalEXT"));
    const auto GetSwapInterval = reinterpret_cast<GetSwapIntervalFunction>(
        wglGetProcAddress("wglGetSwapIntervalEXT"));
    if (!SwapInterval)
    {
        if (!Desc->EnableVSync && Desc->VSyncExplicit)
        {
            EngineLog::Error("RenderCore",
                "OpenGL cannot disable VSync: WGL_EXT_swap_control is unavailable");
            return false;
        }
        if (!Desc->EnableVSync)
        {
            EngineLog::Warning("RenderCore",
                "OpenGL could not disable VSync: WGL_EXT_swap_control is unavailable; keeping driver default");
        }
        Stats.VSyncEnabled = true;
    }
    else
    {
        const int RequestedInterval = Desc->EnableVSync ? 1 : 0;
        if (SwapInterval(RequestedInterval) == FALSE)
        {
            if (Desc->VSyncExplicit)
            {
                EngineLog::Error("RenderCore", "OpenGL swap interval update failed");
                return false;
            }
            EngineLog::Warning("RenderCore", "OpenGL swap interval update failed; continuing with driver default");
            const int EffectiveInterval = GetSwapInterval ? GetSwapInterval() : 1;
            Stats.VSyncEnabled = EffectiveInterval != 0;
        }
        else
        {
            const int EffectiveInterval = GetSwapInterval ? GetSwapInterval() :
                RequestedInterval;
            Stats.VSyncEnabled = EffectiveInterval != 0;
            if (!Desc->EnableVSync && Stats.VSyncEnabled)
            {
                if (Desc->VSyncExplicit)
                {
                    EngineLog::Error("RenderCore",
                        "OpenGL driver kept VSync enabled after an explicit off request");
                    return false;
                }
                EngineLog::Warning("RenderCore",
                    "OpenGL driver kept VSync enabled; continuing without VSync guarantee");
            }
        }
    }

    State->NativeRenderer = std::make_unique<NativeUiRenderer_OpenGL>(State->Dc, State->Context);
    if (!State->NativeRenderer->Initialize())
    {
        EngineLog::Error("RenderCore", "OpenGL native 2D UI renderer initialization failed");
        return false;
    }
#ifndef SHARPENGINE_GAME
    State->RmlAdapter = std::make_unique<RmlUiRenderAdapter>(State->NativeRenderer.get());
#endif
    if (!State->SceneRenderer.Initialize())
    {
        EngineLog::Warning("RenderCore",
            "OpenGL GPU scene renderer is unavailable; CPU fallback remains active");
    }

    Width = Desc->Width;
    Height = Desc->Height;
    Initialized = true;
    Resize(Width, Height);
    Stats.HasFramebuffer = true;
    EngineLog::Info("RenderCore", std::string(
        "Graphics backend initialized: opengl; vsync=") +
        (Stats.VSyncEnabled ? "on" : "off"));
    return true;
}

void RenderBackend_OpenGL::Shutdown()
{
    Initialized = false;
    Width = 0;
    Height = 0;
    State.reset();
}

void RenderBackend_OpenGL::BeginFrame()
{
    if (!Initialized || !MakeCurrent())
    {
        return;
    }
    ++Stats.FramesBegun;
    State->Presented = false;
    State->GpuSceneRendered = false;
    State->NativeRenderer->BeginFrame();
#ifndef SHARPENGINE_GAME
    if (State->RmlAdapter)
    {
        State->RmlAdapter->ResetState();
    }
#endif
    State->SceneRenderer.BeginFrame();
}

void RenderBackend_OpenGL::SubmitFrame(const RenderFrame* Frame)
{
    if (!Initialized || !Frame || Frame->ViewportWidth <= 0 || Frame->ViewportHeight <= 0)
    {
        return;
    }

    const int ViewportX = static_cast<int>(Frame->ViewportX);
    const int ViewportY = static_cast<int>(Frame->ClientHeight - Frame->ViewportY - Frame->ViewportHeight);
    const int ViewportWidth = static_cast<int>(Frame->ViewportWidth);
    const int ViewportHeight = static_cast<int>(Frame->ViewportHeight);
    if (ViewportWidth <= 0 || ViewportHeight <= 0)
    {
        return;
    }
    ++Stats.FramesSubmitted;
    Stats.TriangleVertices += Frame->Triangles.VertexCount;
    Stats.LineVertices += Frame->Lines.VertexCount;

    glUseProgram(0);
    glBindVertexArray(0);
    glBindBuffer(GL_ARRAY_BUFFER, 0);
    glBindBuffer(GL_ELEMENT_ARRAY_BUFFER, 0);
    glPushAttrib(GL_ALL_ATTRIB_BITS);
    glPushClientAttrib(GL_CLIENT_ALL_ATTRIB_BITS);
    glMatrixMode(GL_PROJECTION);
    glPushMatrix();
    glLoadIdentity();
    glOrtho(0, Frame->ViewportWidth, Frame->ViewportHeight, 0, 0, -1);
    glMatrixMode(GL_MODELVIEW);
    glPushMatrix();
    glLoadIdentity();

    glViewport(ViewportX, ViewportY, ViewportWidth, ViewportHeight);
    glEnable(GL_SCISSOR_TEST);
    glScissor(ViewportX, ViewportY, ViewportWidth, ViewportHeight);
    glDisable(GL_TEXTURE_2D);
    glDisable(GL_BLEND);
    glDisable(GL_STENCIL_TEST);
    const bool GpuSceneRendered = State->GpuSceneRendered;
    State->GpuSceneRendered = false;
    if (!GpuSceneRendered || Frame->Triangles.VertexCount > 0)
    {
        glClearColor(0.055f, 0.065f, 0.08f, 1.0f);
        glClear(GL_COLOR_BUFFER_BIT | GL_DEPTH_BUFFER_BIT);
    }
    glEnable(GL_DEPTH_TEST);
    glDepthFunc(GL_LEQUAL);
    glEnable(GL_POLYGON_OFFSET_FILL);
    glPolygonOffset(1.0f, 1.0f);

    DrawVertices(GL_TRIANGLES, Frame->Triangles);
    glDisable(GL_POLYGON_OFFSET_FILL);
    DrawVertices(GL_LINES, Frame->Lines);

    glMatrixMode(GL_MODELVIEW);
    glPopMatrix();
    glMatrixMode(GL_PROJECTION);
    glPopMatrix();
    glPopClientAttrib();
    glPopAttrib();
    State->NativeRenderer->InvalidateState();
}

bool RenderBackend_OpenGL::EnsureGpuMesh(const GpuMeshUpload* Upload)
{
    return Initialized && MakeCurrent() &&
        State->SceneRenderer.EnsureMesh(Upload);
}

bool RenderBackend_OpenGL::EnsureGpuTexture(const GpuTextureUpload* Upload)
{
    return Initialized && MakeCurrent() &&
        State->SceneRenderer.EnsureTexture(Upload);
}

bool RenderBackend_OpenGL::SubmitGpuScene(const GpuSceneFrame* Frame)
{
    State->GpuSceneRendered = Initialized && MakeCurrent() &&
        State->SceneRenderer.Render(Frame);
    if (State && State->NativeRenderer)
    {
        State->NativeRenderer->InvalidateState();
    }
    return State->GpuSceneRendered;
}

bool RenderBackend_OpenGL::SupportsGpuScene() const
{
    return Initialized && State && State->SceneRenderer.IsReady();
}

void RenderBackend_OpenGL::EndFrame()
{
    if (!Initialized)
    {
        return;
    }
    State->NativeRenderer->EndFrame();
    State->Presented = SwapBuffers(State->Dc) != FALSE;
}

void RenderBackend_OpenGL::Resize(uint32_t NewWidth, uint32_t NewHeight)
{
    Width = NewWidth;
    Height = NewHeight;
    Stats.Width = NewWidth;
    Stats.Height = NewHeight;
    if (State && State->NativeRenderer)
    {
        State->NativeRenderer->SetViewport(static_cast<int32_t>(NewWidth), static_cast<int32_t>(NewHeight));
    }
}

void RenderBackend_OpenGL::RequestScreenshot(const wchar_t* Path)
{
    std::vector<unsigned char> Pixels;
    uint32_t ReadWidth{};
    uint32_t ReadHeight{};
    if (Path && ReadPixels(Pixels, ReadWidth, ReadHeight) && WriteRenderCapture(Path, Pixels, ReadWidth, ReadHeight))
    {
        return;
    }
    EngineLog::Error("RenderCore", "OpenGL screenshot failed");
}

INativeUiRenderer* RenderBackend_OpenGL::GetNativeUiRenderer()
{
    return State ? State->NativeRenderer.get() : nullptr;
}

#ifndef SHARPENGINE_GAME
Rml::RenderInterface* RenderBackend_OpenGL::GetUiRenderer()
{
    return State ? State->RmlAdapter.get() : nullptr;
}
#endif

bool RenderBackend_OpenGL::MakeCurrent()
{
    if (!State || !State->Dc || !State->Context)
    {
        return false;
    }
    if (wglGetCurrentContext() == State->Context && wglGetCurrentDC() == State->Dc)
    {
        return true;
    }
    return wglMakeCurrent(State->Dc, State->Context) != FALSE;
}

uint32_t RenderBackend_OpenGL::GetUiDrawCalls() const
{
    return State && State->NativeRenderer ? State->NativeRenderer->GetDrawCalls() : 0;
}

bool RenderBackend_OpenGL::WasPresented() const { return State && State->Presented; }

bool RenderBackend_OpenGL::ReadPixels(std::vector<unsigned char>& Pixels, uint32_t& OutWidth, uint32_t& OutHeight)
{
    if (!Initialized || !MakeCurrent() || !State->Presented)
    {
        return false;
    }
    OutWidth = Width;
    OutHeight = Height;
    Pixels.resize(static_cast<size_t>(OutWidth) * OutHeight * 4u);
    glReadBuffer(GL_FRONT);
    glReadPixels(0, 0, OutWidth, OutHeight, GL_BGRA, GL_UNSIGNED_BYTE, Pixels.data());
    return glGetError() == GL_NO_ERROR;
}

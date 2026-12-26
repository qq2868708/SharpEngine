#include "SharpGl3.h"

PfnGlActiveTexture glActiveTexture = nullptr;
PfnGlAttachShader glAttachShader = nullptr;
PfnGlBindBuffer glBindBuffer = nullptr;
PfnGlBindBufferBase glBindBufferBase = nullptr;
PfnGlBindFramebuffer glBindFramebuffer = nullptr;
PfnGlBindVertexArray glBindVertexArray = nullptr;
PfnGlBlendEquation glBlendEquation = nullptr;
PfnGlBlendEquationSeparate glBlendEquationSeparate = nullptr;
PfnGlBlendFuncSeparate glBlendFuncSeparate = nullptr;
PfnGlBufferData glBufferData = nullptr;
PfnGlBufferSubData glBufferSubData = nullptr;
PfnGlCheckFramebufferStatus glCheckFramebufferStatus = nullptr;
PfnGlCompileShader glCompileShader = nullptr;
PfnGlCreateProgram glCreateProgram = nullptr;
PfnGlCreateShader glCreateShader = nullptr;
PfnGlDeleteBuffers glDeleteBuffers = nullptr;
PfnGlDeleteFramebuffers glDeleteFramebuffers = nullptr;
PfnGlDeleteProgram glDeleteProgram = nullptr;
PfnGlDeleteShader glDeleteShader = nullptr;
PfnGlDeleteVertexArrays glDeleteVertexArrays = nullptr;
PfnGlDisableVertexAttribArray glDisableVertexAttribArray = nullptr;
PfnGlDrawArraysInstanced glDrawArraysInstanced = nullptr;
PfnGlDrawElementsBaseVertex glDrawElementsBaseVertex = nullptr;
PfnGlDrawElementsInstanced glDrawElementsInstanced = nullptr;
PfnGlEnableVertexAttribArray glEnableVertexAttribArray = nullptr;
PfnGlFramebufferTexture2D glFramebufferTexture2D = nullptr;
PfnGlGenBuffers glGenBuffers = nullptr;
PfnGlGenerateMipmap glGenerateMipmap = nullptr;
PfnGlGenFramebuffers glGenFramebuffers = nullptr;
PfnGlGenVertexArrays glGenVertexArrays = nullptr;
PfnGlGetProgramInfoLog glGetProgramInfoLog = nullptr;
PfnGlGetProgramiv glGetProgramiv = nullptr;
PfnGlGetShaderInfoLog glGetShaderInfoLog = nullptr;
PfnGlGetShaderiv glGetShaderiv = nullptr;
PfnGlGetUniformBlockIndex glGetUniformBlockIndex = nullptr;
PfnGlGetUniformLocation glGetUniformLocation = nullptr;
PfnGlLinkProgram glLinkProgram = nullptr;
PfnGlShaderSource glShaderSource = nullptr;
PfnGlUniform1i glUniform1i = nullptr;
PfnGlUniform2f glUniform2f = nullptr;
PfnGlUniform4fv glUniform4fv = nullptr;
PfnGlUniformBlockBinding glUniformBlockBinding = nullptr;
PfnGlUniformMatrix4fv glUniformMatrix4fv = nullptr;
PfnGlUseProgram glUseProgram = nullptr;
PfnGlVertexAttribDivisor glVertexAttribDivisor = nullptr;
PfnGlVertexAttribIPointer glVertexAttribIPointer = nullptr;
PfnGlVertexAttribPointer glVertexAttribPointer = nullptr;

namespace
{
    bool IsValidProc(PROC Proc)
    {
        if (Proc == nullptr)
        {
            return false;
        }
        const auto Value = reinterpret_cast<uintptr_t>(Proc);
        return Value != 1u && Value != 2u && Value != 3u && Value != static_cast<uintptr_t>(-1);
    }

    PROC LoadGlProc(HMODULE OpenGlModule, const char* Name)
    {
        PROC Proc = wglGetProcAddress(Name);
        if (IsValidProc(Proc))
        {
            return Proc;
        }
        if (OpenGlModule != nullptr)
        {
            return GetProcAddress(OpenGlModule, Name);
        }
        return nullptr;
    }

    template<typename TFunction>
    bool LoadRequired(HMODULE OpenGlModule, TFunction& Target, const char* Name, std::string* OutError)
    {
        const PROC Proc = LoadGlProc(OpenGlModule, Name);
        if (!Proc)
        {
            if (OutError)
            {
                *OutError = std::string("Missing OpenGL 3.3 entry point: ") + Name;
            }
            return false;
        }
        Target = reinterpret_cast<TFunction>(Proc);
        return true;
    }
}

namespace SharpGl3
{
    bool Initialize(std::string* OutError)
    {
        const HMODULE OpenGlModule = GetModuleHandleW(L"opengl32.dll");
        const bool Loaded =
            LoadRequired(OpenGlModule, glActiveTexture, "glActiveTexture", OutError) &&
            LoadRequired(OpenGlModule, glAttachShader, "glAttachShader", OutError) &&
            LoadRequired(OpenGlModule, glBindBuffer, "glBindBuffer", OutError) &&
            LoadRequired(OpenGlModule, glBindBufferBase, "glBindBufferBase", OutError) &&
            LoadRequired(OpenGlModule, glBindFramebuffer, "glBindFramebuffer", OutError) &&
            LoadRequired(OpenGlModule, glBindVertexArray, "glBindVertexArray", OutError) &&
            LoadRequired(OpenGlModule, glBlendEquation, "glBlendEquation", OutError) &&
            LoadRequired(OpenGlModule, glBlendEquationSeparate, "glBlendEquationSeparate", OutError) &&
            LoadRequired(OpenGlModule, glBlendFuncSeparate, "glBlendFuncSeparate", OutError) &&
            LoadRequired(OpenGlModule, glBufferData, "glBufferData", OutError) &&
            LoadRequired(OpenGlModule, glBufferSubData, "glBufferSubData", OutError) &&
            LoadRequired(OpenGlModule, glCheckFramebufferStatus, "glCheckFramebufferStatus", OutError) &&
            LoadRequired(OpenGlModule, glCompileShader, "glCompileShader", OutError) &&
            LoadRequired(OpenGlModule, glCreateProgram, "glCreateProgram", OutError) &&
            LoadRequired(OpenGlModule, glCreateShader, "glCreateShader", OutError) &&
            LoadRequired(OpenGlModule, glDeleteBuffers, "glDeleteBuffers", OutError) &&
            LoadRequired(OpenGlModule, glDeleteFramebuffers, "glDeleteFramebuffers", OutError) &&
            LoadRequired(OpenGlModule, glDeleteProgram, "glDeleteProgram", OutError) &&
            LoadRequired(OpenGlModule, glDeleteShader, "glDeleteShader", OutError) &&
            LoadRequired(OpenGlModule, glDeleteVertexArrays, "glDeleteVertexArrays", OutError) &&
            LoadRequired(OpenGlModule, glDisableVertexAttribArray, "glDisableVertexAttribArray", OutError) &&
            LoadRequired(OpenGlModule, glDrawArraysInstanced, "glDrawArraysInstanced", OutError) &&
            LoadRequired(OpenGlModule, glDrawElementsBaseVertex, "glDrawElementsBaseVertex", OutError) &&
            LoadRequired(OpenGlModule, glDrawElementsInstanced, "glDrawElementsInstanced", OutError) &&
            LoadRequired(OpenGlModule, glEnableVertexAttribArray, "glEnableVertexAttribArray", OutError) &&
            LoadRequired(OpenGlModule, glFramebufferTexture2D, "glFramebufferTexture2D", OutError) &&
            LoadRequired(OpenGlModule, glGenBuffers, "glGenBuffers", OutError) &&
            LoadRequired(OpenGlModule, glGenerateMipmap, "glGenerateMipmap", OutError) &&
            LoadRequired(OpenGlModule, glGenFramebuffers, "glGenFramebuffers", OutError) &&
            LoadRequired(OpenGlModule, glGenVertexArrays, "glGenVertexArrays", OutError) &&
            LoadRequired(OpenGlModule, glGetProgramInfoLog, "glGetProgramInfoLog", OutError) &&
            LoadRequired(OpenGlModule, glGetProgramiv, "glGetProgramiv", OutError) &&
            LoadRequired(OpenGlModule, glGetShaderInfoLog, "glGetShaderInfoLog", OutError) &&
            LoadRequired(OpenGlModule, glGetShaderiv, "glGetShaderiv", OutError) &&
            LoadRequired(OpenGlModule, glGetUniformBlockIndex, "glGetUniformBlockIndex", OutError) &&
            LoadRequired(OpenGlModule, glGetUniformLocation, "glGetUniformLocation", OutError) &&
            LoadRequired(OpenGlModule, glLinkProgram, "glLinkProgram", OutError) &&
            LoadRequired(OpenGlModule, glShaderSource, "glShaderSource", OutError) &&
            LoadRequired(OpenGlModule, glUniform1i, "glUniform1i", OutError) &&
            LoadRequired(OpenGlModule, glUniform2f, "glUniform2f", OutError) &&
            LoadRequired(OpenGlModule, glUniform4fv, "glUniform4fv", OutError) &&
            LoadRequired(OpenGlModule, glUniformBlockBinding, "glUniformBlockBinding", OutError) &&
            LoadRequired(OpenGlModule, glUniformMatrix4fv, "glUniformMatrix4fv", OutError) &&
            LoadRequired(OpenGlModule, glUseProgram, "glUseProgram", OutError) &&
            LoadRequired(OpenGlModule, glVertexAttribDivisor, "glVertexAttribDivisor", OutError) &&
            LoadRequired(OpenGlModule, glVertexAttribIPointer, "glVertexAttribIPointer", OutError) &&
            LoadRequired(OpenGlModule, glVertexAttribPointer, "glVertexAttribPointer", OutError);
        if (!Loaded)
        {
            Shutdown();
            return false;
        }
        return true;
    }

    void Shutdown()
    {
        glActiveTexture = nullptr;
        glAttachShader = nullptr;
        glBindBuffer = nullptr;
        glBindBufferBase = nullptr;
        glBindFramebuffer = nullptr;
        glBindVertexArray = nullptr;
        glBlendEquation = nullptr;
        glBlendEquationSeparate = nullptr;
        glBlendFuncSeparate = nullptr;
        glBufferData = nullptr;
        glBufferSubData = nullptr;
        glCheckFramebufferStatus = nullptr;
        glCompileShader = nullptr;
        glCreateProgram = nullptr;
        glCreateShader = nullptr;
        glDeleteBuffers = nullptr;
        glDeleteFramebuffers = nullptr;
        glDeleteProgram = nullptr;
        glDeleteShader = nullptr;
        glDeleteVertexArrays = nullptr;
        glDisableVertexAttribArray = nullptr;
        glDrawArraysInstanced = nullptr;
        glDrawElementsBaseVertex = nullptr;
        glDrawElementsInstanced = nullptr;
        glEnableVertexAttribArray = nullptr;
        glFramebufferTexture2D = nullptr;
        glGenBuffers = nullptr;
        glGenerateMipmap = nullptr;
        glGenFramebuffers = nullptr;
        glGenVertexArrays = nullptr;
        glGetProgramInfoLog = nullptr;
        glGetProgramiv = nullptr;
        glGetShaderInfoLog = nullptr;
        glGetShaderiv = nullptr;
        glGetUniformBlockIndex = nullptr;
        glGetUniformLocation = nullptr;
        glLinkProgram = nullptr;
        glShaderSource = nullptr;
        glUniform1i = nullptr;
        glUniform2f = nullptr;
        glUniform4fv = nullptr;
        glUniformBlockBinding = nullptr;
        glUniformMatrix4fv = nullptr;
        glUseProgram = nullptr;
        glVertexAttribDivisor = nullptr;
        glVertexAttribIPointer = nullptr;
        glVertexAttribPointer = nullptr;
    }
}

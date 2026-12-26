#pragma once

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <Windows.h>
#include <GL/gl.h>

#include <cstddef>
#include <cstdint>
#include <string>

using GLchar = char;
using GLsizeiptr = ptrdiff_t;
using GLintptr = ptrdiff_t;

#ifndef GL_TEXTURE0
#define GL_TEXTURE0 0x84C0
#endif
#ifndef GL_TEXTURE1
#define GL_TEXTURE1 0x84C1
#endif
#ifndef GL_TEXTURE2
#define GL_TEXTURE2 0x84C2
#endif
#ifndef GL_TEXTURE3
#define GL_TEXTURE3 0x84C3
#endif
#ifndef GL_ACTIVE_TEXTURE
#define GL_ACTIVE_TEXTURE 0x84E0
#endif

#ifndef GL_CLAMP_TO_EDGE
#define GL_CLAMP_TO_EDGE 0x812F
#endif
#ifndef GL_CLAMP_TO_BORDER
#define GL_CLAMP_TO_BORDER 0x812D
#endif
#ifndef GL_MIRRORED_REPEAT
#define GL_MIRRORED_REPEAT 0x8370
#endif

#ifndef GL_BGRA
#define GL_BGRA 0x80E1
#endif
#ifndef GL_R8
#define GL_R8 0x8229
#endif
#ifndef GL_RGBA16F
#define GL_RGBA16F 0x881A
#endif
#ifndef GL_SRGB8_ALPHA8
#define GL_SRGB8_ALPHA8 0x8C43
#endif
#ifndef GL_DEPTH_COMPONENT24
#define GL_DEPTH_COMPONENT24 0x81A6
#endif
#ifndef GL_DEPTH_COMPONENT32F
#define GL_DEPTH_COMPONENT32F 0x8CAC
#endif
#ifndef GL_FRAMEBUFFER_SRGB
#define GL_FRAMEBUFFER_SRGB 0x8DB9
#endif

#ifndef GL_FUNC_ADD
#define GL_FUNC_ADD 0x8006
#endif
#ifndef GL_BLEND_DST_RGB
#define GL_BLEND_DST_RGB 0x80C8
#endif
#ifndef GL_BLEND_SRC_RGB
#define GL_BLEND_SRC_RGB 0x80C9
#endif
#ifndef GL_BLEND_DST_ALPHA
#define GL_BLEND_DST_ALPHA 0x80CA
#endif
#ifndef GL_BLEND_SRC_ALPHA
#define GL_BLEND_SRC_ALPHA 0x80CB
#endif
#ifndef GL_BLEND_EQUATION_RGB
#define GL_BLEND_EQUATION_RGB 0x8009
#endif
#ifndef GL_BLEND_EQUATION_ALPHA
#define GL_BLEND_EQUATION_ALPHA 0x883D
#endif

#ifndef GL_ARRAY_BUFFER
#define GL_ARRAY_BUFFER 0x8892
#endif
#ifndef GL_ELEMENT_ARRAY_BUFFER
#define GL_ELEMENT_ARRAY_BUFFER 0x8893
#endif
#ifndef GL_ARRAY_BUFFER_BINDING
#define GL_ARRAY_BUFFER_BINDING 0x8894
#endif
#ifndef GL_ELEMENT_ARRAY_BUFFER_BINDING
#define GL_ELEMENT_ARRAY_BUFFER_BINDING 0x8895
#endif
#ifndef GL_STREAM_DRAW
#define GL_STREAM_DRAW 0x88E0
#endif
#ifndef GL_STATIC_DRAW
#define GL_STATIC_DRAW 0x88E4
#endif
#ifndef GL_DYNAMIC_DRAW
#define GL_DYNAMIC_DRAW 0x88E8
#endif
#ifndef GL_UNIFORM_BUFFER
#define GL_UNIFORM_BUFFER 0x8A11
#endif
#ifndef GL_UNIFORM_BUFFER_BINDING
#define GL_UNIFORM_BUFFER_BINDING 0x8A28
#endif
#ifndef GL_INVALID_INDEX
#define GL_INVALID_INDEX 0xFFFFFFFFu
#endif
#ifndef GL_VERTEX_ARRAY_BINDING
#define GL_VERTEX_ARRAY_BINDING 0x85B5
#endif

#ifndef GL_FRAGMENT_SHADER
#define GL_FRAGMENT_SHADER 0x8B30
#endif
#ifndef GL_VERTEX_SHADER
#define GL_VERTEX_SHADER 0x8B31
#endif
#ifndef GL_COMPILE_STATUS
#define GL_COMPILE_STATUS 0x8B81
#endif
#ifndef GL_LINK_STATUS
#define GL_LINK_STATUS 0x8B82
#endif
#ifndef GL_INFO_LOG_LENGTH
#define GL_INFO_LOG_LENGTH 0x8B84
#endif
#ifndef GL_CURRENT_PROGRAM
#define GL_CURRENT_PROGRAM 0x8B8D
#endif

#ifndef GL_FRAMEBUFFER
#define GL_FRAMEBUFFER 0x8D40
#endif
#ifndef GL_READ_FRAMEBUFFER
#define GL_READ_FRAMEBUFFER 0x8CA8
#endif
#ifndef GL_DRAW_FRAMEBUFFER
#define GL_DRAW_FRAMEBUFFER 0x8CA9
#endif
#ifndef GL_DRAW_FRAMEBUFFER_BINDING
#define GL_DRAW_FRAMEBUFFER_BINDING 0x8CA6
#endif
#ifndef GL_READ_FRAMEBUFFER_BINDING
#define GL_READ_FRAMEBUFFER_BINDING 0x8CAA
#endif
#ifndef GL_FRAMEBUFFER_COMPLETE
#define GL_FRAMEBUFFER_COMPLETE 0x8CD5
#endif
#ifndef GL_COLOR_ATTACHMENT0
#define GL_COLOR_ATTACHMENT0 0x8CE0
#endif
#ifndef GL_DEPTH_ATTACHMENT
#define GL_DEPTH_ATTACHMENT 0x8D00
#endif

using PfnGlActiveTexture = void (APIENTRY*)(GLenum Texture);
using PfnGlAttachShader = void (APIENTRY*)(GLuint Program, GLuint Shader);
using PfnGlBindBuffer = void (APIENTRY*)(GLenum Target, GLuint Buffer);
using PfnGlBindBufferBase = void (APIENTRY*)(GLenum Target, GLuint Index, GLuint Buffer);
using PfnGlBindFramebuffer = void (APIENTRY*)(GLenum Target, GLuint Framebuffer);
using PfnGlBindVertexArray = void (APIENTRY*)(GLuint Array);
using PfnGlBlendEquation = void (APIENTRY*)(GLenum Mode);
using PfnGlBlendEquationSeparate = void (APIENTRY*)(GLenum ModeRgb, GLenum ModeAlpha);
using PfnGlBlendFuncSeparate = void (APIENTRY*)(GLenum SrcRgb, GLenum DstRgb, GLenum SrcAlpha, GLenum DstAlpha);
using PfnGlBufferData = void (APIENTRY*)(GLenum Target, GLsizeiptr Size, const void* Data, GLenum Usage);
using PfnGlBufferSubData = void (APIENTRY*)(GLenum Target, GLintptr Offset, GLsizeiptr Size, const void* Data);
using PfnGlCheckFramebufferStatus = GLenum (APIENTRY*)(GLenum Target);
using PfnGlCompileShader = void (APIENTRY*)(GLuint Shader);
using PfnGlCreateProgram = GLuint (APIENTRY*)();
using PfnGlCreateShader = GLuint (APIENTRY*)(GLenum Type);
using PfnGlDeleteBuffers = void (APIENTRY*)(GLsizei Count, const GLuint* Buffers);
using PfnGlDeleteFramebuffers = void (APIENTRY*)(GLsizei Count, const GLuint* Framebuffers);
using PfnGlDeleteProgram = void (APIENTRY*)(GLuint Program);
using PfnGlDeleteShader = void (APIENTRY*)(GLuint Shader);
using PfnGlDeleteVertexArrays = void (APIENTRY*)(GLsizei Count, const GLuint* Arrays);
using PfnGlDisableVertexAttribArray = void (APIENTRY*)(GLuint Index);
using PfnGlDrawArraysInstanced = void (APIENTRY*)(GLenum Mode, GLint First, GLsizei Count, GLsizei InstanceCount);
using PfnGlDrawElementsBaseVertex = void (APIENTRY*)(GLenum Mode, GLsizei Count, GLenum Type, const void* Indices, GLint BaseVertex);
using PfnGlDrawElementsInstanced = void (APIENTRY*)(GLenum Mode, GLsizei Count, GLenum Type, const void* Indices, GLsizei InstanceCount);
using PfnGlEnableVertexAttribArray = void (APIENTRY*)(GLuint Index);
using PfnGlFramebufferTexture2D = void (APIENTRY*)(GLenum Target, GLenum Attachment, GLenum TexTarget, GLuint Texture, GLint Level);
using PfnGlGenBuffers = void (APIENTRY*)(GLsizei Count, GLuint* Buffers);
using PfnGlGenerateMipmap = void (APIENTRY*)(GLenum Target);
using PfnGlGenFramebuffers = void (APIENTRY*)(GLsizei Count, GLuint* Framebuffers);
using PfnGlGenVertexArrays = void (APIENTRY*)(GLsizei Count, GLuint* Arrays);
using PfnGlGetProgramInfoLog = void (APIENTRY*)(GLuint Program, GLsizei BufSize, GLsizei* Length, GLchar* InfoLog);
using PfnGlGetProgramiv = void (APIENTRY*)(GLuint Program, GLenum Pname, GLint* Params);
using PfnGlGetShaderInfoLog = void (APIENTRY*)(GLuint Shader, GLsizei BufSize, GLsizei* Length, GLchar* InfoLog);
using PfnGlGetShaderiv = void (APIENTRY*)(GLuint Shader, GLenum Pname, GLint* Params);
using PfnGlGetUniformBlockIndex = GLuint (APIENTRY*)(GLuint Program, const GLchar* UniformBlockName);
using PfnGlGetUniformLocation = GLint (APIENTRY*)(GLuint Program, const GLchar* Name);
using PfnGlLinkProgram = void (APIENTRY*)(GLuint Program);
using PfnGlShaderSource = void (APIENTRY*)(GLuint Shader, GLsizei Count, const GLchar* const* String, const GLint* Length);
using PfnGlUniform1i = void (APIENTRY*)(GLint Location, GLint V0);
using PfnGlUniform2f = void (APIENTRY*)(GLint Location, GLfloat V0, GLfloat V1);
using PfnGlUniform4fv = void (APIENTRY*)(GLint Location, GLsizei Count, const GLfloat* Value);
using PfnGlUniformBlockBinding = void (APIENTRY*)(GLuint Program, GLuint UniformBlockIndex, GLuint UniformBlockBinding);
using PfnGlUniformMatrix4fv = void (APIENTRY*)(GLint Location, GLsizei Count, GLboolean Transpose, const GLfloat* Value);
using PfnGlUseProgram = void (APIENTRY*)(GLuint Program);
using PfnGlVertexAttribDivisor = void (APIENTRY*)(GLuint Index, GLuint Divisor);
using PfnGlVertexAttribIPointer = void (APIENTRY*)(GLuint Index, GLint Size, GLenum Type, GLsizei Stride, const void* Pointer);
using PfnGlVertexAttribPointer = void (APIENTRY*)(GLuint Index, GLint Size, GLenum Type, GLboolean Normalized, GLsizei Stride, const void* Pointer);

extern PfnGlActiveTexture glActiveTexture;
extern PfnGlAttachShader glAttachShader;
extern PfnGlBindBuffer glBindBuffer;
extern PfnGlBindBufferBase glBindBufferBase;
extern PfnGlBindFramebuffer glBindFramebuffer;
extern PfnGlBindVertexArray glBindVertexArray;
extern PfnGlBlendEquation glBlendEquation;
extern PfnGlBlendEquationSeparate glBlendEquationSeparate;
extern PfnGlBlendFuncSeparate glBlendFuncSeparate;
extern PfnGlBufferData glBufferData;
extern PfnGlBufferSubData glBufferSubData;
extern PfnGlCheckFramebufferStatus glCheckFramebufferStatus;
extern PfnGlCompileShader glCompileShader;
extern PfnGlCreateProgram glCreateProgram;
extern PfnGlCreateShader glCreateShader;
extern PfnGlDeleteBuffers glDeleteBuffers;
extern PfnGlDeleteFramebuffers glDeleteFramebuffers;
extern PfnGlDeleteProgram glDeleteProgram;
extern PfnGlDeleteShader glDeleteShader;
extern PfnGlDeleteVertexArrays glDeleteVertexArrays;
extern PfnGlDisableVertexAttribArray glDisableVertexAttribArray;
extern PfnGlDrawArraysInstanced glDrawArraysInstanced;
extern PfnGlDrawElementsBaseVertex glDrawElementsBaseVertex;
extern PfnGlDrawElementsInstanced glDrawElementsInstanced;
extern PfnGlEnableVertexAttribArray glEnableVertexAttribArray;
extern PfnGlFramebufferTexture2D glFramebufferTexture2D;
extern PfnGlGenBuffers glGenBuffers;
extern PfnGlGenerateMipmap glGenerateMipmap;
extern PfnGlGenFramebuffers glGenFramebuffers;
extern PfnGlGenVertexArrays glGenVertexArrays;
extern PfnGlGetProgramInfoLog glGetProgramInfoLog;
extern PfnGlGetProgramiv glGetProgramiv;
extern PfnGlGetShaderInfoLog glGetShaderInfoLog;
extern PfnGlGetShaderiv glGetShaderiv;
extern PfnGlGetUniformBlockIndex glGetUniformBlockIndex;
extern PfnGlGetUniformLocation glGetUniformLocation;
extern PfnGlLinkProgram glLinkProgram;
extern PfnGlShaderSource glShaderSource;
extern PfnGlUniform1i glUniform1i;
extern PfnGlUniform2f glUniform2f;
extern PfnGlUniform4fv glUniform4fv;
extern PfnGlUniformBlockBinding glUniformBlockBinding;
extern PfnGlUniformMatrix4fv glUniformMatrix4fv;
extern PfnGlUseProgram glUseProgram;
extern PfnGlVertexAttribDivisor glVertexAttribDivisor;
extern PfnGlVertexAttribIPointer glVertexAttribIPointer;
extern PfnGlVertexAttribPointer glVertexAttribPointer;

namespace SharpGl3
{
    bool Initialize(std::string* OutError = nullptr);
    void Shutdown();
}

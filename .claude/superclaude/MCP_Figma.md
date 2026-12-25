# Figma MCP Server

**Purpose**: Design-to-code automation with semantic design context from Figma files

## Overview

Figma MCP bridges the gap between visual design and production code by enabling AI tools to understand design semantically. Instead of guessing from screenshots, AI assistants get structured context including components, styles, variables, design tokens, and Code Connect mappings.

## Available Implementations

### 1. Figma Official Dev Mode MCP (Beta)
- **Official Figma Integration** (Recommended for production teams)
- Requires: Dev or Full seat on Professional/Organization/Enterprise plans
- Supported editors: VS Code, Cursor, Windsurf, Claude Code
- Two modes: Local (desktop app) and Remote (hosted endpoint)

### 2. Framelink MCP for Figma
- **Community Project** (Optimized for Cursor)
- Simplifies and translates Figma API responses
- Reduces context to most relevant layout/styling information
- Requires: Figma API key (any plan)

### 3. TimHolden/figma-mcp-server
- **Advanced Features** (Variable/theme management)
- Supports batch operations and dependency analysis
- Requires: Figma API key

## Triggers
- Design implementation requests: "implement this Figma design", "code this frame"
- Component generation from Figma links
- Design system integration: design tokens, variables, styles
- UI validation against Figma designs
- Design-to-code workflows requiring pixel-perfect implementation
- `/figma` command or Figma URL patterns

## Choose When
- **Over Magic (21st.dev)**: When you have specific Figma designs to implement
- **With Magic**: Figma provides design → Magic handles component patterns
- **For design systems**: When design tokens and variables must match Figma exactly
- **For pixel-perfect implementation**: When fidelity to designer's intent is critical
- **Not for generic UI**: If no Figma design exists, use Magic for pattern-based generation

## Works Best With
- **Magic**: Figma provides design context → Magic generates framework-specific components
- **Sequential**: Sequential plans implementation strategy → Figma provides design specs
- **Context7**: Figma design tokens → Context7 maps to framework design systems
- **Playwright**: Figma provides expected UI → Playwright validates implementation

## Usage Patterns

### Selection-Based (Local Server Only)
```
1. Select a frame/layer in Figma desktop app
2. Prompt AI: "Implement my current Figma selection"
3. AI retrieves design context from selected node
```

### Link-Based (Both Local & Remote)
```
1. Copy Figma link: https://figma.com/file/xyz/Frame-Name
2. Prompt AI: "Implement this Figma design: [paste link]"
3. AI fetches design data via MCP
```

### Design Token Extraction
```
1. Reference Figma file with design variables
2. Prompt AI: "Extract design tokens from Figma"
3. AI retrieves variables, styles, and theme configurations
```

## Configuration

### Official Figma MCP (Remote)
```json
// .mcp.json
{
  "mcpServers": {
    "figma-remote": {
      "command": "npx",
      "args": [
        "-y",
        "@figma/mcp-server-figma",
        "--remote"
      ]
    }
  }
}
```

### Framelink MCP (API Key)
```json
// .mcp.json
{
  "mcpServers": {
    "figma-framelink": {
      "command": "npx",
      "args": [
        "-y",
        "figma-developer-mcp",
        "--figma-api-key=YOUR_FIGMA_API_KEY",
        "--stdio"
      ]
    }
  }
}
```

### Environment Variables
```bash
FIGMA_API_KEY=your_api_key_here  # For Framelink/TimHolden servers
# Official server uses OAuth authentication flow
```

## Available Tools (Official Server)

| Tool | Purpose | Input |
|------|---------|-------|
| **get_figma_node** | Fetch design node metadata | Figma URL or node ID |
| **get_design_tokens** | Extract variables, styles, themes | File key |
| **get_code_connect** | Retrieve Code Connect mappings | Component ID |
| **generate_code** | Get AI-generated implementation | Node context |
| **validate_implementation** | Compare code vs design | Node ID + code |

## Integration Workflows

### Design-to-Code Flow
```
1. Designer shares Figma link
2. Developer pastes link in AI assistant
3. Figma MCP retrieves semantic design data
4. Magic MCP generates framework-specific code
5. Playwright MCP validates implementation
```

### Design System Sync
```
1. Figma MCP extracts design tokens
2. Sequential MCP analyzes token-to-code mapping
3. Context7 MCP provides framework patterns
4. Update codebase design system variables
```

### Component Library Generation
```
1. Figma MCP accesses component library
2. Extract component specifications
3. Magic MCP generates React/Vue components
4. Serena MCP updates project memory
```

## Examples

### Basic Design Implementation
```
User: "Implement this Figma design: https://figma.com/file/abc123/Login-Form"
Assistant: [Uses Figma MCP to fetch design] → [Uses Magic to generate component]
```

### Design Token Extraction
```
User: "Extract design tokens from our Figma design system"
Figma MCP: Returns variables, styles, color palettes, typography scales
Assistant: Generates CSS/SCSS variables matching Figma exactly
```

### Validation Against Design
```
User: "Check if my implementation matches the Figma design"
Figma MCP: Retrieves expected layout, spacing, colors
Playwright MCP: Takes screenshot of implementation
Sequential MCP: Analyzes differences and suggests fixes
```

### Component Refinement
```
User: "Update this button to match Figma design"
Figma MCP: Provides button specs (padding, colors, states)
Magic MCP: Refines component implementation
```

## Best Practices

### When to Use Figma MCP
✅ **Use Figma MCP**:
- Existing Figma designs to implement
- Design system synchronization needs
- Pixel-perfect implementation requirements
- Design token extraction
- Code-to-design validation

❌ **Don't Use Figma MCP**:
- No Figma design available (use Magic)
- Generic UI patterns (use Magic + 21st.dev)
- Backend logic (not design-related)
- Simple explanations (native Claude)

### Performance Optimization
- **Cache design data**: Reduce API calls for repeated access
- **Selective context**: Request only needed nodes, not entire files
- **Batch operations**: Combine multiple design queries
- **Remote vs Local**: Remote for CI/CD, Local for development

### Security Considerations
- **API Key Protection**: Never commit Figma API keys to repositories
- **OAuth for Official**: Use OAuth flow for team authentication
- **Scope Limitation**: Request minimum required permissions
- **Access Control**: Verify team members have appropriate Figma seats

## Comparison: Figma vs Magic

| Aspect | Figma MCP | Magic (21st.dev) |
|--------|-----------|------------------|
| **Source** | Specific Figma designs | Pattern library |
| **Fidelity** | Pixel-perfect to design | Modern best practices |
| **Requires** | Figma design files | No design needed |
| **Use Case** | Implement existing designs | Generate from patterns |
| **Design System** | Exact token matching | Framework conventions |
| **Workflow** | Designer → Developer | Direct development |

## Recommended Workflow

1. **Design Phase**: Use Figma for design creation
2. **Handoff**: Share Figma link with development team
3. **Implementation**:
   - Figma MCP for design context
   - Magic MCP for framework code
   - Sequential MCP for complex logic
4. **Validation**: Playwright MCP for visual regression
5. **Maintenance**: Serena MCP for project memory

## Troubleshooting

| Issue | Check | Fix |
|-------|-------|-----|
| **Authentication fails** | API key or OAuth | Verify credentials, re-authenticate |
| **No design data** | Figma file permissions | Check file access rights |
| **Rate limits** | API usage | Implement caching, reduce requests |
| **Desktop app required** | Using local server | Switch to remote server or install app |
| **Code generation fails** | Design complexity | Simplify design or break into smaller parts |

## Rate Limits & Plans

**Official Figma MCP**:
- Beta: Rate limits not yet announced
- Requires: Dev or Full seat (Professional+ plans)

**Community Servers**:
- Figma API limits: 1000 requests/minute
- Cache responses to stay within limits

## Future Enhancements

Figma's roadmap for MCP:
- ✅ Remote server (no desktop app required)
- 🔄 Deeper codebase integration
- 🔄 Simpler Code Connect setup
- ⏳ Enhanced variable management
- ⏳ Multi-file component libraries

## Additional Resources

- [Official Figma MCP Docs](https://developers.figma.com/docs/figma-mcp-server/)
- [Figma Blog: MCP Announcement](https://www.figma.com/blog/introducing-figma-mcp-server/)
- [Framelink MCP GitHub](https://github.com/GLips/Figma-Context-MCP)
- [MCP Protocol Specification](https://modelcontextprotocol.io)
- [Figma API Documentation](https://www.figma.com/developers/api)

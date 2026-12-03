namespace Flock.Providers.Npm;

/// <summary>
/// Spots typosquats: names a slip away from a package most projects depend on. A match is
/// evidence for a reviewer, not a verdict; plenty of honest packages have close names.
/// </summary>
public static class NpmPopularPackages
{
    /// <summary>Some of the most depended-on npm packages. Squatters copy these.</summary>
    private static readonly HashSet<string> Names = new(StringComparer.Ordinal)
    {
        "@angular/core", "@babel/core", "@babel/runtime", "@emotion/react", "@nestjs/core", "@prisma/client",
        "@reduxjs/toolkit", "@tanstack/react-query", "@types/node", "@types/react", "@types/react-dom",
        "@typescript-eslint/parser", "@vitejs/plugin-react", "@vue/compiler-sfc", "acorn", "ajv", "ansi-regex",
        "ansi-styles", "antd", "async", "autoprefixer", "aws-sdk", "axios", "babel-loader", "bcrypt",
        "bluebird", "body-parser", "bootstrap", "brace-expansion", "browserslist", "buffer", "chalk",
        "cheerio", "chokidar", "classnames", "colors", "commander", "concurrently", "cookie-parser",
        "core-js", "cors", "cross-env", "cross-spawn", "css-loader", "date-fns", "dayjs", "debug",
        "dotenv", "electron", "esbuild", "eslint", "eslint-plugin-react", "express", "fast-glob",
        "firebase", "follow-redirects", "fs-extra", "glob", "graceful-fs", "graphql", "handlebars",
        "helmet", "html-webpack-plugin", "http-proxy", "husky", "immer", "inquirer", "jest", "jquery",
        "js-yaml", "jsdom", "jsonwebtoken", "knex", "lint-staged", "lodash", "lodash-es", "lru-cache",
        "luxon", "minimatch", "minimist", "mkdirp", "mocha", "moment", "mongodb", "mongoose", "ms",
        "mysql", "mysql2", "nanoid", "next", "node-fetch", "nodemon", "npm", "nuxt", "object-assign",
        "passport", "pg", "picocolors", "pinia", "playwright", "postcss", "prettier", "primevue",
        "prop-types", "puppeteer", "qs", "react", "react-dom", "react-redux", "react-router",
        "react-router-dom", "redis", "redux", "request", "rimraf", "rollup", "rxjs", "sass", "semver",
        "sequelize", "sharp", "socket.io", "source-map", "styled-components", "supports-color",
        "svelte", "tailwindcss", "terser", "through2", "tslib", "ts-node", "typescript", "underscore",
        "uuid", "validator", "vite", "vitest", "vue", "vue-router", "webpack", "webpack-cli", "ws",
        "yargs", "zod",
    };

    private const int MinimumLength = 4;

    /// <summary>The popular package <paramref name="name"/> looks like a slip of, or null.</summary>
    public static string? Resembles(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length < MinimumLength || Names.Contains(name))
        {
            return null;
        }

        var squashed = Squash(name);
        foreach (var popular in Names)
        {
            if (popular.Length < MinimumLength)
            {
                continue;
            }

            if (Squash(popular) == squashed || OneSlip(name, popular))
            {
                return popular;
            }
        }

        return null;
    }

    // "cross-env", "cross_env" and "crossenv" read the same to a person typing them.
    private static string Squash(string name) =>
        new([.. name.Where(c => c is not ('-' or '_' or '.'))]);

    /// <summary>One insertion, deletion, substitution or swap of neighbours (Damerau-Levenshtein distance 1).</summary>
    private static bool OneSlip(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 1 || a == b)
        {
            return false;
        }

        var i = 0;
        while (i < a.Length && i < b.Length && a[i] == b[i])
        {
            i++;
        }

        if (a.Length == b.Length)
        {
            // A substitution, or two neighbours swapped.
            return a[(i + 1)..] == b[(i + 1)..]
                || (i + 1 < a.Length && a[i] == b[i + 1] && a[i + 1] == b[i] && a[(i + 2)..] == b[(i + 2)..]);
        }

        return a.Length > b.Length ? a[(i + 1)..] == b[i..] : a[i..] == b[(i + 1)..];
    }
}
